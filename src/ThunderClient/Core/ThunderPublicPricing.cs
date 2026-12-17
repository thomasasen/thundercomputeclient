using System.Net;
using System.Text.Json;

namespace ThunderClient.Core;

/// <summary>
/// Read-only, fail-closed quotation from the same /v2/pricing and /v2/specs
/// endpoints used by the official Thunder CLI. No API tokens are supplied.
/// This is an estimate, not a server-enforced billing cap.
/// </summary>
public sealed class ThunderPublicPricing(HttpClient http)
{
    public const string ApiOrigin = "https://api.thundercompute.com:8443/";
    public sealed record Quote(string GpuKey, decimal HourlyUsd, int Vcpus, int DiskGb);

    public sealed record StorageQuote(Quote Quote, int MinimumDiskGb, int MaximumDiskGb);

    public async Task<IReadOnlyDictionary<string, Quote>> QuoteAsync(
        IReadOnlyList<GpuChoice> choices, int gpuCount, int diskGb,
        CancellationToken ct = default)
    {
        var results = await QuoteCoreAsync(choices, gpuCount, diskGb, 1, ct);
        return results.ToDictionary(x => x.Key, x => x.Value.Quote, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Read the provider range and compute the quote for exactly the selected disk.
    /// No guessing or silently adjusting an explicitly entered size.
    /// </summary>
    public async Task<StorageQuote> QuoteStorageAsync(GpuChoice gpu, int gpuCount,
        int minimumRequiredGb, int? requestedDiskGb, CancellationToken ct = default)
    {
        var results = await QuoteCoreAsync(new[] { gpu }, gpuCount,
            requestedDiskGb, minimumRequiredGb, ct);
        return results[gpu.Key];
    }

    private async Task<IReadOnlyDictionary<string, StorageQuote>> QuoteCoreAsync(
        IReadOnlyList<GpuChoice> choices, int gpuCount, int? requestedDiskGb,
        int minimumRequiredGb, CancellationToken ct)
    {
        if (choices.Count == 0 || gpuCount < 1 || minimumRequiredGb < 1 ||
            (requestedDiskGb.HasValue && requestedDiskGb.Value < minimumRequiredGb))
            throw new InvalidOperationException("Keine gültige Hardware zur Live-Preisprüfung: Diskbedarf mindestens " + minimumRequiredGb + " GB.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        using var pricing = await FetchAsync("v2/pricing", deadline.Token);
        using var specs = await FetchAsync("v2/specs", deadline.Token);
        if (!pricing.RootElement.TryGetProperty("pricing", out var rates) ||
            rates.ValueKind != JsonValueKind.Object ||
            !specs.RootElement.TryGetProperty("specs", out var configurations) ||
            configurations.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(
                "Thunder hat kein vollständiges v2-Preis-/Spezifikationsschema geliefert.");

        static decimal Rate(JsonElement rates, string key)
        {
            if (!rates.TryGetProperty(key, out var value) ||
                !value.TryGetDecimal(out var cost) || cost <= 0)
                throw new InvalidDataException(
                    "Thunder-Preisangabe unvollständig oder nicht positiv: " + key);
            return cost;
        }

        var cpuRate = Rate(rates, "additional_vcpus");
        var diskRate = Rate(rates, "disk_gb");
        var result = new Dictionary<string, StorageQuote>(StringComparer.OrdinalIgnoreCase);
        foreach (var gpu in choices)
        {
            // Match Thunder's official CLI canonical A100 80GB key (a100xl).
            var key = ThunderGpuNames.ToProviderKey(gpu.Key) + "_x" + gpuCount;
            if (!configurations.TryGetProperty(key, out var spec) ||
                spec.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    "Thunder-Spezifikation für GPU-Konfiguration fehlt: " + key +
                    ". Aktuell gemeldete Schlüssel für " + gpuCount + " GPU(s): " +
                    string.Join(", ", configurations.EnumerateObject()
                        .Select(x => x.Name)
                        .Where(x => x.EndsWith("_x" + gpuCount, StringComparison.OrdinalIgnoreCase))
                        .Take(12)) +
                    ". Keine kostenpflichtige Instanz angelegt.");
            if (!spec.TryGetProperty("vcpuOptions", out var options) ||
                options.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Thunder-vCPU-Optionen fehlen: " + key);
            var cpuChoices = options.EnumerateArray()
                .Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray();
            if (cpuChoices.Length == 0 || !cpuChoices.Contains(gpu.Vcpus))
                throw new InvalidDataException(
                    "Die gewählten " + gpu.Vcpus + " vCPUs sind laut Thunder-Spezifikation nicht zulässig: " + key);
            if (!spec.TryGetProperty("storageGB", out var storage) ||
                storage.ValueKind != JsonValueKind.Object ||
                !storage.TryGetProperty("min", out var diskMin) ||
                !storage.TryGetProperty("max", out var diskMax) ||
                !diskMin.TryGetInt32(out var min) ||
                !diskMax.TryGetInt32(out var max) || min < 1 || max < min)
                throw new InvalidDataException("Thunder-Diskbereich fehlt oder ist ungültig: " + key);
            var usableMinimum = Math.Max(minimumRequiredGb, min);
            if (usableMinimum > max)
                throw new InvalidDataException($"Thunder erlaubt für {key} {min}–{max} GB Disk, das Modell benötigt mindestens {minimumRequiredGb} GB Planungsspeicher. Kein Pod erstellt.");
            var diskGb = requestedDiskGb ?? usableMinimum;
            if (diskGb < usableMinimum || diskGb > max)
                throw new InvalidDataException($"Die Diskgröße {diskGb} GB ist für {key} nicht zulässig. Thunder: {min}–{max} GB; für diese Konfiguration: {usableMinimum}–{max} GB. Kein Pod erstellt.");
            if (!spec.TryGetProperty("vramGB", out var vram) ||
                !vram.TryGetInt32(out var vramGb) || vramGb < gpu.VramGb)
                throw new InvalidDataException(
                    "Die Anbieter-Spezifikation bestätigt nicht die erforderlichen " +
                    gpu.VramGb + " GB VRAM: " + key);
            var providerPrice = Rate(rates, key) +
                Math.Max(0, gpu.Vcpus - cpuChoices.Min()) * cpuRate +
                Math.Max(0, diskGb - 100 * gpuCount) * diskRate;
            // Never let a stale, incorrect, or user-edited local number
            // override the higher of provider and published conservative rates.
            var approved = Math.Max(providerPrice,
                Estimates.Hourly(gpu, gpuCount, diskGb));
            result.Add(gpu.Key, new StorageQuote(new Quote(gpu.Key, approved, gpu.Vcpus, diskGb), min, max));
        }
        return result;
    }

    public sealed record RunningInstanceQuote(
        decimal HourlyUsd, decimal GpuHourlyUsd, decimal AdditionalCpuHourlyUsd,
        decimal AdditionalDiskHourlyUsd, string InstanceId, int CpuCores,
        int GpuCount, int StorageGb, DateTimeOffset CheckedAt);

    /// <summary>
    /// Read-only published Thunder on-demand tariff for the CURRENT selected
    /// RUNNING instance hardware, not an invoice or historical billing total.
    /// Never substitute the GUI's planned CPU count for actual cpuCores.
    /// </summary>
    public async Task<RunningInstanceQuote> QuoteRunningInstanceAsync(
        InstanceItem instance, CancellationToken ct = default)
    {
        if (instance.Status != "RUNNING" || instance.CpuCores <= 0 ||
            instance.StorageGb <= 0 || instance.GpuCount <= 0)
            throw new InvalidOperationException(
                "Thunder meldet keine vollständige RUNNING-Hardware (cpuCores, numGpus, storage). " +
                "Kein angeblich tatsächlicher Tarif wird berechnet.");

        var gpuKey = ThunderGpuNames.ToProviderKey(instance.Gpu) + "_x" + instance.GpuCount;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        using var pricing = await FetchAsync("v2/pricing", deadline.Token);
        using var specs = await FetchAsync("v2/specs", deadline.Token);
        if (!pricing.RootElement.TryGetProperty("pricing", out var rates) ||
            rates.ValueKind != JsonValueKind.Object ||
            !specs.RootElement.TryGetProperty("specs", out var configurations) ||
            configurations.ValueKind != JsonValueKind.Object ||
            !configurations.TryGetProperty(gpuKey, out var spec) ||
            spec.ValueKind != JsonValueKind.Object ||
            !spec.TryGetProperty("vcpuOptions", out var cpuOptions) ||
            cpuOptions.ValueKind != JsonValueKind.Array ||
            !spec.TryGetProperty("storageGB", out var storage) ||
            !storage.TryGetProperty("min", out var minStorage) ||
            !storage.TryGetProperty("max", out var maxStorage) ||
            !minStorage.TryGetInt32(out var minimumDisk) ||
            !maxStorage.TryGetInt32(out var maximumDisk))
            throw new InvalidDataException("Thunder-Livetarif oder Hardware-Spezifikation unvollständig.");

        static decimal ReadRate(JsonElement rates, string key)
        {
            if (!rates.TryGetProperty(key, out var value) ||
                !value.TryGetDecimal(out var rate) || rate <= 0)
                throw new InvalidDataException("Thunder-Livetarif für " + key + " nicht verfügbar.");
            return rate;
        }

        var choices = cpuOptions.EnumerateArray()
            .Where(option => option.TryGetInt32(out _))
            .Select(option => option.GetInt32()).ToArray();
        if (choices.Length == 0 || !choices.Contains(instance.CpuCores) ||
            instance.StorageGb < minimumDisk || instance.StorageGb > maximumDisk)
            throw new InvalidDataException(
                "Aktuelle Pod-Hardware stimmt nicht mit Thunder-Preisspezifikationen überein; " +
                "Tarif wird nicht geraten.");

        var gpu = ReadRate(rates, gpuKey);
        var cpu = Math.Max(0, instance.CpuCores - choices.Min()) *
            ReadRate(rates, "additional_vcpus");
        var disk = Math.Max(0, instance.StorageGb - 100 * instance.GpuCount) *
            ReadRate(rates, "disk_gb");
        return new RunningInstanceQuote(gpu + cpu + disk, gpu, cpu, disk,
            instance.Id, instance.CpuCores, instance.GpuCount, instance.StorageGb,
            DateTimeOffset.UtcNow);
    }

    private async Task<JsonDocument> FetchAsync(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiOrigin + path);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized ||
            response.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException(
                "Thunder verweigert die anonyme Preisabfrage. Kostenpflichtiger Create ist " +
                "ohne bestätigten Live-Preis gesperrt; keine Zugangsdaten in URLs angeben.");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var bounded = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (bounded.Length + count > 200_000)
                throw new InvalidDataException("Thunder-Preis-/Spec-Antwort ist unerwartet groß.");
            bounded.Write(buffer, 0, count);
        }
        bounded.Position = 0;
        return await JsonDocument.ParseAsync(bounded, cancellationToken: ct);
    }
}
