using System.Net.Http;
using System.Text.Json;
using Velopack;
using Velopack.Sources;

namespace VTrack;

internal interface IAppUpdates
{
    bool Installed { get; }
    Task<string?> Check(CancellationToken ct);
    Task Download(IProgress<int> progress, CancellationToken ct);
    Task<string?> Notes(string version, CancellationToken ct);
    void Restart();
}

internal sealed class AppUpdates : IAppUpdates
{
    internal const string PackageId = "VTrack.App";
    // Set to the exact release version only when stored captures can benefit from new recognition logic.
    internal const string? RecognitionRelease = "0.4.17";
    internal static string Version => typeof(AppUpdates).Assembly.GetName().Version!.ToString(3);
    readonly UpdateManager manager;
    UpdateInfo? available;
    VelopackAsset? ready;

    // Read the latest stable release assets directly, without sharing GitHub's anonymous API quota.
    public AppUpdates() : this(new UpdateManager(new SimpleWebSource(
        "https://github.com/mounismoun/VTrack/releases/latest/download/"))) { }

    internal AppUpdates(UpdateManager manager) => this.manager = manager;
    public bool Installed => manager.IsInstalled && manager.AppId == PackageId;

    internal static bool Allowed(VelopackAsset asset, SemanticVersion current) =>
        asset.PackageId == PackageId && asset.Type == VelopackAssetType.Full &&
        asset.Version > current && !asset.Version.IsPrerelease && asset.Size > 0 &&
        asset.SHA256 is { Length: 64 } && asset.SHA256.All(char.IsAsciiHexDigit) &&
        asset.FileName == $"{PackageId}-{asset.Version}-full.nupkg";

    public async Task<string?> Check(CancellationToken ct)
    {
        available = null;
        ready = null;
        if (!Installed) throw new InvalidOperationException();
        var next = await manager.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromSeconds(15),ct).ConfigureAwait(false);
        if (next == null) return null;
        if (next.IsDowngrade || !Allowed(next.TargetFullRelease,manager.CurrentVersion!))
            throw new InvalidDataException("배포 패키지 정보를 확인할 수 없습니다.");
        available = next;
        return next.TargetFullRelease.Version.ToString();
    }

    static readonly HttpClient github = new() { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 512 * 1024 };

    public async Task<string?> Notes(string version, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/mounismoun/VTrack/releases/tags/v{Uri.EscapeDataString(version)}");
        request.Headers.UserAgent.ParseAdd($"VTrack/{Version}");
        using var response = await github.SendAsync(request,ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        return json.RootElement.GetProperty("body").GetString()?.Trim();
    }

    public async Task Download(IProgress<int> progress, CancellationToken ct)
    {
        var next = available ?? throw new InvalidOperationException();
        ready = null;
        await manager.DownloadUpdatesAsync(next,progress.Report,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var asset = next.TargetFullRelease;
        // Also verify a package reused from a previous, interrupted update.
        var path = Path.Combine(Velopack.Locators.VelopackLocator.Current.PackagesDir!,asset.FileName);
        await using var stream = File.OpenRead(path);
        if (stream.Length != asset.Size || !Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream,ct))
                .Equals(asset.SHA256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("업데이트 파일을 확인할 수 없습니다.");
        ready = asset;
    }

    public void Restart() => manager.WaitExitThenApplyUpdates(ready ?? throw new InvalidOperationException(),
        silent:false,restart:true);
}
