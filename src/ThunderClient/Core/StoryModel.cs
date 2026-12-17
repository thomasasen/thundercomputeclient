using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThunderClient.Core;

// Separate text-model runtime, not a ComfyUI workflow. The private upstream
// bootstrap and profile are fetched at exactly one tested repository revision.
public static class StoryModel
{
    public const string Revision = "30ec437a1ff20054a802fc157b47fc870740fab2";
    public const string Alias = "painted-fantasy-v41-q8";
    public const int Port = 8000;
    // Conservative total-disk planning floor; the provider's live minimum may be higher.
    public const int DiskGb = 80;

    public static int? ParseRequestedDisk(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (!int.TryParse(input.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var gb) || gb < DiskGb)
            throw new InvalidOperationException($"Disk leer lassen (automatisch) oder eine ganze Zahl ab {DiskGb} GB eingeben.");
        return gb;
    }
    private const string Api = "https://api.github.com/repos/thomasasen/runpodllms/contents/";

    public static void RequireEmptyProvider(IReadOnlyCollection<InstanceItem> existing)
    {
        if (existing.Count != 0)
            throw new InvalidOperationException("Thunder meldet bereits einen Pod. Vorhandenen Pod auswählen; keine zweite Instanz wird automatisch angelegt.");
    }

    public static bool MatchesCreatedPod(InstanceItem created, InstanceItem current) =>
        !string.IsNullOrWhiteSpace(created.Id) && created.Id == current.Id &&
        !string.IsNullOrWhiteSpace(current.Uuid) &&
        (string.IsNullOrWhiteSpace(created.Uuid) || created.Uuid == current.Uuid);

    public static async Task<(string Bootstrap, string Profile)> FetchAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("GitHub-Lesetoken mit Contents: Read für runpodllms erforderlich.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(30) };
        async Task<string> Fetch(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + path + "?ref=" + Revision);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.UserAgent.ParseAdd("ThunderComputeClient/0.1");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("runpodllms nicht lesbar. GitHub-PAT muss zusätzlich Contents: Read für dieses private Repository erlauben. HTTP " + (int)response.StatusCode);
            await response.Content.LoadIntoBufferAsync(150_000, ct);
            using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (data.RootElement.GetProperty("encoding").GetString() != "base64")
                throw new InvalidDataException("Unerwartetes GitHub-Dateiformat.");
            return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(data.RootElement.GetProperty("content").GetString() ?? ""));
        }
        var bootstrap = await Fetch("bootstrap.py");
        var profile = await Fetch("models/" + Alias + "/model.json");
        using var parsed = JsonDocument.Parse(profile);
        if (parsed.RootElement.GetProperty("alias").GetString() != Alias ||
            !bootstrap.StartsWith("#!/usr/bin/env python3", StringComparison.Ordinal))
            throw new InvalidDataException("Ungültiges LLM-Profil.");
        return (bootstrap, profile);
    }

    public static string BuildLaunchScript(string bootstrap, string profile, string key)
    {
        if (!Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{32,128}\z"))
            throw new ArgumentException("Ungültiger Modell-API-Key.");
        string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        // Secret is only sent via SSH stdin and inherited in process environment.
        // No key in remote files, logs, or command-line arguments.
        return """
set -eu
umask 077
root="$HOME/.thunder-story"
mkdir -p "$root/models/painted-fantasy-v41-q8" "$root/workspace"
exec 9>"$root/launch.lock"
flock -n 9 || { echo "Storytelling-Start läuft bereits."; exit 1; }
if ! flock -n "$root/server.lock" true; then
  echo "Storytelling läuft oder lädt bereits. Status im Remote-Log prüfen."; exit 1
fi
python3 - "$root/workspace" <<'PY'
import os, shutil, socket, subprocess, sys
gpus = subprocess.check_output(["nvidia-smi", "--query-gpu=memory.total,memory.free", "--format=csv,noheader,nounits"], text=True).strip().splitlines()
if len(gpus) != 1 or any(int(v.strip()) < n for v, n in zip(gpus[0].split(","), (45000, 42000))):
    sys.exit("Eine freie GPU mit mindestens 48 GB VRAM erforderlich.")
cache = os.path.join(sys.argv[1], "runpodllms", "assets", "43500b7ef146181d046c33f0a4edacbdcc6c5971bd293cdadc314f93840c2526", "MS3.2-PaintedFantasy-v4.1-24B-Q8_0.gguf")
if shutil.disk_usage(sys.argv[1]).free < (5 if os.path.isfile(cache) else 35) * 10**9:
    sys.exit("Zu wenig freier Speicher für Modell und Runtime.")
with socket.socket() as sock:
    try: sock.bind(("127.0.0.1", 8000))
    except OSError: sys.exit("Port 8000 belegt; vorhandenen Dienst nicht überschreiben.")
PY
""" + "\n" +
            "printf %s '" + B64(bootstrap) + "' | base64 -d > \"$root/bootstrap.py\"\n" +
            "printf %s '" + B64(profile) + "' | base64 -d > \"$root/models/" + Alias + "/model.json\"\n" +
            "export RUNPODLLMS_API_KEY='" + key + "'\n" +
            """
export RUNPODLLMS_MODEL=painted-fantasy-v41-q8 RUNPODLLMS_BIND_HOST=127.0.0.1
export RUNPODLLMS_WORKSPACE="$root/workspace"
unset RUNPODLLMS_CONTEXT_LENGTH
nohup flock -n "$root/server.lock" python3 "$root/bootstrap.py" > "$root/server.log" 2>&1 < /dev/null 9>&- &
unset RUNPODLLMS_API_KEY
sleep 2
if ! kill -0 "$!" 2>/dev/null; then tail -n 15 "$root/server.log"; exit 1; fi
echo "Painted Fantasy startet im Hintergrund. Download und GPU-Ladevorgang abwarten."
""";
    }

    public static string BuildStatusScript(string key)
    {
        if (!Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{32,128}\z")) throw new ArgumentException("Ungültiger Modell-API-Key.");
        return "export RUNPODLLMS_API_KEY='" + key + "'\n" + """
root="$HOME/.thunder-story"
if [ -f "$root/server.log" ]; then tail -n 30 "$root/server.log"; fi
python3 - <<'PY'
import os, json, urllib.request
req = urllib.request.Request("http://127.0.0.1:8000/v1/models", headers={"Authorization":"Bearer " + os.environ["RUNPODLLMS_API_KEY"]})
with urllib.request.urlopen(req, timeout=4) as result:
    models = json.load(result)["data"]
if not any(m["id"] == "painted-fantasy-v41-q8" for m in models):
    raise SystemExit("Falsches Modell auf Port 8000.")
print("Painted Fantasy API antwortet.")
PY
""";
    }
}
