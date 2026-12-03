using System.IO;
using StarterNG.Application;
using StarterNG.Domain.Settings;
using StarterNG.Infrastructure.Adapters;
using StarterNG.Tests.Fakes;

namespace StarterNG.Tests;

/// <summary>
/// The start marker the simulator leaves while it starts (crashdumps/session.json,
/// utilities/sessionstate.cpp), the failed starts it tells of and the safe mode offered after them.
/// </summary>
public class LaunchGuardTests
{
    private const string Marker =
        "{\"schema\":\"eu07.session/1\",\"session_id\":\"5f0c2c7e-9a1b-4c55-8d3e-2b8f61a0c9d4\",\"short_id\":\"MSZ-7K3FQ-9QX2M\"," +
        "\"pid\":4242,\"written_unix\":1796260000,\"git_sha\":\"f4d31e78\",\"phase\":\"scenery_loading\",\"renderer\":\"vulkan\"," +
        "\"launcher\":\"starterng/1.5.0\",\"safe_mode\":false}";

    private static (InMemoryFileSystem Files, LaunchGuard Guard) Setup(bool running = false)
    {
        var files = new InMemoryFileSystem();
        return (files, new LaunchGuard(files, new GamePaths("game"), TestLog.Over(files), _ => running));
    }

    [Fact]
    public void Without_a_marker_the_start_before_went_well()
    {
        var (_, guard) = Setup();
        Assert.Null(guard.Inspect());
        Assert.Equal(0, guard.ConsecutiveFailures);
    }

    [Fact]
    public void A_marker_of_a_process_that_is_gone_is_a_failed_start_counted_once()
    {
        var (files, guard) = Setup();
        files.WithFile(guard.MarkerPath, Marker);

        var offer = guard.Inspect();

        Assert.NotNull(offer);
        Assert.Equal("scenery_loading", offer!.Last.Phase);
        Assert.Equal("vulkan", offer.Last.Renderer);
        Assert.Equal("MSZ-7K3FQ-9QX2M", offer.Last.ShortId);
        Assert.Equal(1, offer.Level);
        Assert.False(files.FileExists(guard.MarkerPath));
        Assert.True(files.FileExists(guard.MarkerPath + ".failed"));
        // counted once: the next look finds nothing, and the count stays for the next failure
        Assert.Null(guard.Inspect());
    }

    [Fact]
    public void A_marker_of_a_simulator_still_starting_is_no_failure()
    {
        var (files, guard) = Setup(running: true);
        files.WithFile(guard.MarkerPath, Marker);
        Assert.Null(guard.Inspect());
        Assert.True(files.FileExists(guard.MarkerPath));
    }

    [Fact]
    public void Failures_in_a_row_raise_the_level_and_a_start_that_went_well_ends_the_row()
    {
        var (files, guard) = Setup();
        files.WithFile(guard.MarkerPath, Marker);
        Assert.Equal(1, guard.Inspect()!.Level);
        files.WithFile(guard.MarkerPath, Marker);
        Assert.Equal(2, guard.Inspect()!.Level);
        files.WithFile(guard.MarkerPath, Marker);
        files.WithFile(guard.MarkerPath, Marker);
        Assert.Equal(3, guard.Inspect()!.Level);

        // the start after went to its first frame: the simulator took its marker away
        Assert.Null(guard.Inspect());
        Assert.Equal(0, guard.ConsecutiveFailures);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"schema\":\"something/1\",\"phase\":\"startup\"}")]
    [InlineData("[1,2,3]")]
    public void What_is_no_marker_is_left_alone(string text)
    {
        Assert.Null(LaunchGuard.Parse(text));
    }

    [Fact]
    public void The_safe_mode_takes_the_other_renderer_than_the_one_that_failed()
    {
        var settings = new SimulatorSettings();
        var afterVulkan = SafeModePlan.For(new SafeModeOffer(new FailedStart("gfx_init", "vulkan", false, "", 1), 1), settings);
        Assert.Equal("default", afterVulkan.Renderer);
        Assert.False(afterVulkan.LeastSettings);
        Assert.False(afterVulkan.RebuildShaderCache);

        var afterOpenGl = SafeModePlan.For(new SafeModeOffer(new FailedStart("gfx_init", "default", true, "", 1), 2), settings);
        Assert.Equal("vulkan", afterOpenGl.Renderer);
        Assert.True(afterOpenGl.LeastSettings);
        Assert.True(afterOpenGl.RebuildShaderCache);
    }

    [Fact]
    public void The_safe_mode_changes_a_copy_and_the_players_settings_stay()
    {
        var settings = new SimulatorSettings { RendererWord = "vulkan", MaxTextureSize = 8192 };
        var safe = SafeMode.Apply(settings, new SafeModePlan("default", LeastSettings: false, RebuildShaderCache: false));

        Assert.Null(safe.RendererWord);
        Assert.Equal("default", SafeMode.RendererOf(safe));
        Assert.True(GraphicsPreset.Low.Matches(safe) || safe.MaxTextureSize < 8192);
        Assert.Equal("vulkan", settings.RendererWord);
        Assert.Equal(8192, settings.MaxTextureSize);

        var vulkan = SafeMode.Apply(new SimulatorSettings(), new SafeModePlan("vulkan", true, true));
        Assert.Equal("vulkan", vulkan.RendererWord);
    }

    [Fact]
    public void The_shader_cache_goes_and_the_record_of_driver_crashes_stays()
    {
        var cacheFiles = new InMemoryFileSystem();
        var environment = new FakeEnvironment().AsWindows("C:/Users/kolejarz/AppData/Roaming");
        string cache = Path.Combine("C:/Users/kolejarz/AppData/Roaming", "MaSzyna", "cache", "vulkan14");
        cacheFiles.WithFile(Path.Combine(cache, "shaders", "mat_default.frag.0123.spv"), "spirv")
             .WithFile(Path.Combine(cache, "pipelines.bin"), "cache")
             .WithFile(Path.Combine(cache, "driver_crashes.txt"), "water_snowlayer.comp");

        int removed = SafeMode.RebuildShaderCache(cacheFiles, environment, TestLog.Over(cacheFiles));

        Assert.Equal(2, removed);
        Assert.False(cacheFiles.FileExists(Path.Combine(cache, "pipelines.bin")));
        Assert.True(cacheFiles.FileExists(Path.Combine(cache, "driver_crashes.txt")));
    }
}
