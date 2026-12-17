using DotnetDeployer.Configuration;
using DotnetDeployer.Deployment;
using DotnetDeployer.Domain;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Zafiro.DivineBytes;

namespace DotnetDeployer.Tests.Deployment;

public class GitHubReleaseDeployerDryRunTests
{
    [Fact]
    public async Task Dry_run_lists_each_zsync_right_after_its_AppImage()
    {
        var sink = new CapturingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var packages = new[]
        {
            AppImage("Calculator-1.0-x86_64.AppImage"),
            new GeneratedPackage
            {
                FileName = "calculator-1.0-linux-x86_64.deb",
                Type = PackageType.Deb,
                Architecture = Architecture.X64,
                Content = ByteSource.FromString("deb")
            },
            AppImage("Calculator-1.0-aarch64.AppImage")
        };

        var result = await new GitHubReleaseDeployer().Deploy(
            new GitHubConfig { Owner = "SuperJMN", Repo = "Calculator" },
            "1.0",
            packages.ToAsyncEnumerable(),
            dryRun: true,
            logger);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        Assert.Equal(
            [
                "[DRY-RUN] Would upload: \"Calculator-1.0-x86_64.AppImage\"",
                "[DRY-RUN] Would upload: \"Calculator-1.0-x86_64.AppImage.zsync\"",
                "[DRY-RUN] Would upload: \"calculator-1.0-linux-x86_64.deb\"",
                "[DRY-RUN] Would upload: \"Calculator-1.0-aarch64.AppImage\"",
                "[DRY-RUN] Would upload: \"Calculator-1.0-aarch64.AppImage.zsync\""
            ],
            sink.Messages.Where(message => message.StartsWith("[DRY-RUN] Would upload", StringComparison.Ordinal)));
    }

    private static GeneratedPackage AppImage(string fileName)
    {
        return new GeneratedPackage
        {
            FileName = fileName,
            Type = PackageType.AppImage,
            Architecture = Architecture.X64,
            Content = ByteSource.FromString("appimage"),
            UpdateInformation = "gh-releases-zsync|SuperJMN|Calculator|latest|Calculator-*-x86_64.AppImage.zsync",
            Sidecars = [new PackageSidecar(fileName + ".zsync", ByteSource.FromString("zsync"))]
        };
    }

    private sealed class CapturingSink : ILogEventSink
    {
        private readonly List<LogEvent> events = [];

        public IEnumerable<string> Messages => events.Select(logEvent => logEvent.RenderMessage());

        public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }
}
