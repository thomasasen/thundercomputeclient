using ThunderClient.Core;
using Xunit;

namespace ThunderClient.Tests;

public sealed class StoryModelTests
{
    private static readonly string Key = new string('a', 64);

    [Fact]
    public void StoryBootstrapUsesSeparatePrivateLoopbackRuntime()
    {
        var script = StoryModel.BuildLaunchScript("#!/usr/bin/env python3\n", "{}", Key);
        Assert.Contains("RUNPODLLMS_BIND_HOST=127.0.0.1", script);
        Assert.Contains("RUNPODLLMS_MODEL=painted-fantasy-v41-q8", script);
        Assert.Contains("flock -n", script);
        Assert.Contains("memory.total,memory.free", script);
        Assert.Contains("base64 -d", script);
        Assert.DoesNotContain("comfyui-workspace", script);
        Assert.DoesNotContain("curl --api-key", script);
        Assert.Contains("unset RUNPODLLMS_API_KEY", script);
        Assert.Matches("^[a-f0-9]{40}$", StoryModel.Revision);
        Assert.Equal(8000, StoryModel.Port);
        Assert.Equal(80, StoryModel.DiskGb);
    }

    [Fact]
    public void BlankDiskMeansAutomaticAndManualInputNeedsModelPlanningFloor()
    {
        Assert.Null(StoryModel.ParseRequestedDisk(""));
        Assert.Null(StoryModel.ParseRequestedDisk("  "));
        Assert.Equal(100, StoryModel.ParseRequestedDisk("100"));
        Assert.Equal(150, StoryModel.ParseRequestedDisk(" 150 "));
        Assert.Throws<InvalidOperationException>(() => StoryModel.ParseRequestedDisk("79"));
        Assert.Throws<InvalidOperationException>(() => StoryModel.ParseRequestedDisk("100.5"));
        Assert.Throws<InvalidOperationException>(() => StoryModel.ParseRequestedDisk("100 GB"));
    }

    [Fact]
    public void DuplicateProviderPodsAndChangedIdentitiesAreRejected()
    {
        var created = new InstanceItem("pod-1", "uuid-1", "", "CREATING", "a6000", "", 0, null);
        var running = created with { Status = "RUNNING", Ip = "127.0.0.1", Port = 22 };
        StoryModel.RequireEmptyProvider(Array.Empty<InstanceItem>());
        Assert.Throws<InvalidOperationException>(() => StoryModel.RequireEmptyProvider(new[] { running }));
        Assert.True(StoryModel.MatchesCreatedPod(created, running));
        Assert.False(StoryModel.MatchesCreatedPod(created, running with { Uuid = "uuid-2" }));
        Assert.False(StoryModel.MatchesCreatedPod(created, running with { Id = "pod-2" }));
        Assert.True(StoryModel.MatchesCreatedPod(created with { Uuid = "" }, running));
        Assert.False(StoryModel.MatchesCreatedPod(created with { Uuid = "" }, running with { Uuid = "" }));
    }

    [Fact]
    public void RejectsShellInjectionAndVerifiesModelAlias()
    {
        Assert.Throws<ArgumentException>(() => StoryModel.BuildLaunchScript("x", "{}", "'; echo unsafe"));
        Assert.Throws<ArgumentException>(() => StoryModel.BuildStatusScript("short"));
        var script = StoryModel.BuildStatusScript(Key);
        Assert.Contains("127.0.0.1:8000/v1/models", script);
        Assert.Contains("painted-fantasy-v41-q8", script);
        Assert.Contains("Bearer ", script);
    }
}
