using System.Net;
using System.Text;
using ThunderClient.Core;
using Xunit;

namespace ThunderClient.Tests;

public class ThunderPublicPricingTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public bool Protected;
        public bool MissingA100;
        public bool A100PriceSurge;
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (Protected) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            var content = path switch
            {
                "/v2/pricing" => A100PriceSurge
                    ? """{"pricing":{"a6000_x1":0.35,"l40_x1":0.79,"a100xl_x1":1.95,"additional_vcpus":0.04,"disk_gb":0.0003}}"""
                    : """{"pricing":{"a6000_x1":0.35,"l40_x1":0.79,"a100xl_x1":1.09,"additional_vcpus":0.04,"disk_gb":0.0003}}""",
                "/v2/specs" => MissingA100
                    ? """{"specs":{"a6000_x1":{"vramGB":48,"vcpuOptions":[6,8],"storageGB":{"min":100,"max":500}},"l40_x1":{"vramGB":48,"vcpuOptions":[6,8,10,12],"storageGB":{"min":100,"max":500}}}}"""
                    : """{"specs":{"a6000_x1":{"vramGB":48,"vcpuOptions":[6,8],"storageGB":{"min":100,"max":500}},"l40_x1":{"vramGB":48,"vcpuOptions":[6,8,10,12],"storageGB":{"min":100,"max":500}},"a100xl_x1":{"vramGB":80,"vcpuOptions":[4,8,12],"storageGB":{"min":100,"max":500}}}}""",
                _ => throw new InvalidOperationException("Undokumentierter Endpunkt")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(content, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task StoryAutoDiskSelectsProviderMinimumRatherThanInvalid80Gb()
    {
        using var http = new HttpClient(new FakeHandler());
        var service = new ThunderPublicPricing(http);
        var gpu = new GpuChoice("a6000", "RTX A6000", 48, 6, .35m);
        var plan = await service.QuoteStorageAsync(gpu, 1, 80, null);
        Assert.Equal(100, plan.MinimumDiskGb);
        Assert.Equal(500, plan.MaximumDiskGb);
        Assert.Equal(100, plan.Quote.DiskGb);
        Assert.Equal("a6000", plan.Quote.GpuKey);
        Assert.Equal(6, plan.Quote.Vcpus);
        Assert.Equal(plan.Quote.HourlyUsd, (await service.QuoteAsync([gpu], 1, 100))["a6000"].HourlyUsd);
    }

    [Fact]
    public async Task StoryManualDiskIsQuotedExactlyAndOutOfRangeIsNotSilentlyChanged()
    {
        using var http = new HttpClient(new FakeHandler());
        var service = new ThunderPublicPricing(http);
        var gpu = new GpuChoice("a6000", "RTX A6000", 48, 6, .35m);
        var manual = await service.QuoteStorageAsync(gpu, 1, 80, 160);
        Assert.Equal(160, manual.Quote.DiskGb);
        Assert.True(manual.Quote.HourlyUsd > (await service.QuoteStorageAsync(gpu, 1, 80, null)).Quote.HourlyUsd);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.QuoteStorageAsync(gpu, 1, 80, 80));
        Assert.Contains("100–500", error.Message);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.QuoteStorageAsync(gpu, 1, 80, 501));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.QuoteStorageAsync(gpu, 1, 600, null));
    }

    [Fact]
    public async Task StoryAutoDiskRespectsPlanningFloorAndGpuSpecificSpec()
    {
        using var http = new HttpClient(new FakeHandler());
        var service = new ThunderPublicPricing(http);
        var gpu = new GpuChoice("l40", "L40", 48, 6, .79m);
        Assert.Equal(130, (await service.QuoteStorageAsync(gpu, 1, 130, null)).Quote.DiskGb);
        Assert.Equal(100, (await service.QuoteStorageAsync(gpu, 1, 80, null)).Quote.DiskGb);
    }

    [Fact]
    public async Task LiveRunningTariffUsesActualPodCpuDiskAndGpuInsteadOfUiPlan()
    {
        using var http = new HttpClient(new FakeHandler());
        var pod = new InstanceItem("4", "uuid", "Live", "RUNNING",
            "l40", "127.0.0.1", 2222, DateTimeOffset.UtcNow, 149, 1, 12);
        var quote = await new ThunderPublicPricing(http).QuoteRunningInstanceAsync(pod);
        Assert.Equal("4", quote.InstanceId);
        Assert.Equal(12, quote.CpuCores);
        Assert.Equal(149, quote.StorageGb);
        Assert.Equal(0.79m + (12-6)*0.04m + 49*0.0003m, quote.HourlyUsd);
        Assert.Equal(0.79m, quote.GpuHourlyUsd);
        Assert.Equal(6*0.04m, quote.AdditionalCpuHourlyUsd);
    }

    [Fact]
    public async Task MissingActualCpuOrStoppedPodDoesNotInventACharge()
    {
        using var http = new HttpClient(new FakeHandler());
        var service = new ThunderPublicPricing(http);
        var running = new InstanceItem("4", "uuid", "Live", "RUNNING",
            "l40", "127.0.0.1", 2222, DateTimeOffset.UtcNow, 149, 1);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.QuoteRunningInstanceAsync(running));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.QuoteRunningInstanceAsync(running with
                { Status = "STOPPED", CpuCores = 12 }));
    }

    [Fact]
    public async Task UnknownGpuDoesNotFallBackToAnUnrelatedTariff()
    {
        using var http = new HttpClient(new FakeHandler());
        var pod = new InstanceItem("4", "uuid", "Live", "RUNNING",
            "new-unknown-gpu", "127.0.0.1", 2222, DateTimeOffset.UtcNow, 149, 1, 12);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ThunderPublicPricing(http).QuoteRunningInstanceAsync(pod));
    }

    [Fact]
    public async Task ProviderCpuAndDiskRatesCannotPassFalseBudget()
    {
        using var http = new HttpClient(new FakeHandler());
        var quotes = await new ThunderPublicPricing(http).QuoteAsync(
            [new GpuChoice("l40", "L40", 48, 12, .79m)], 1, 149);
        Assert.True(quotes["l40"].HourlyUsd > 1.04m);
        Assert.True(quotes["l40"].HourlyUsd > .85m);
    }

    [Fact]
    public async Task InvalidVcpuOrDiskConfigurationsAreRejectedBeforeCreate()
    {
        using var http = new HttpClient(new FakeHandler());
        var service = new ThunderPublicPricing(http);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.QuoteAsync([new GpuChoice("l40","L40",48,16,.79m)], 1, 149));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.QuoteAsync([new GpuChoice("l40","L40",48,12,.79m)], 1, 550));
    }

    [Fact]
    public async Task A100UsesThunderCanonicalA100xlSpecAndLivePrice()
    {
        using var http = new HttpClient(new FakeHandler());
        var gpu = new GpuChoice("a100", "A100 80 GB", 80, 8, 1.09m);
        Assert.Equal("a100xl", ThunderGpuNames.ToProviderKey(gpu.Key));
        var quotes = await new ThunderPublicPricing(http).QuoteAsync([gpu], 1, 211);
        Assert.Single(quotes);
        Assert.True(quotes.ContainsKey("a100")); // local UI identity remains stable
        Assert.InRange(quotes["a100"].HourlyUsd, 1.28m, 1.29m);
    }

    [Fact]
    public async Task PriceSurgeFromThunderCannotBeUnderquotedByLocalA100Estimate()
    {
        using var http = new HttpClient(new FakeHandler { A100PriceSurge = true });
        var quotes = await new ThunderPublicPricing(http).QuoteAsync(
            [new GpuChoice("a100", "A100 80 GB", 80, 8, 1.09m)], 1, 211);
        Assert.True(quotes["a100"].HourlyUsd > 2.14m);
        Assert.True(quotes["a100"].HourlyUsd > 1.35m);
    }

    [Fact]
    public async Task MissingCanonicalA100SpecFailsClosedRatherThanUsingAliasOrGuess()
    {
        using var http = new HttpClient(new FakeHandler { MissingA100 = true });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new ThunderPublicPricing(http).QuoteAsync(
                [new GpuChoice("a100", "A100 80 GB", 80, 8, 1.09m)], 1, 211));
        Assert.Contains("a100xl_x1", error.Message);
        Assert.Contains("Keine kostenpflichtige Instanz", error.Message);
    }

    [Fact]
    public async Task LivePricingAuthFailureBlocksPaidCreation()
    {
        using var http = new HttpClient(new FakeHandler { Protected = true });
        var service = new ThunderPublicPricing(http);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.QuoteAsync([new GpuChoice("l40","L40",48,12,.79m)], 1, 149));
        Assert.Contains("gesperrt", error.Message);
    }
}
