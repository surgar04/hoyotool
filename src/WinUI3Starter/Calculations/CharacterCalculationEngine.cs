using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WinUI3Starter.Calculations;

/// <summary>独立的本地面板计算入口。沿用上游 JavaScript 规则语义，应用通过版本化 JSON 协议读取结果。</summary>
public sealed class CharacterCalculationEngine
{
    private const int ProtocolVersion = 1;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _engineDirectory;
    private readonly string? _nodeExecutable;

    public CharacterCalculationEngine(string? engineDirectory = null, string? nodeExecutable = null)
    {
        _engineDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(engineDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "PanelEngine") : engineDirectory);
        _nodeExecutable = string.IsNullOrWhiteSpace(nodeExecutable) ? null : nodeExecutable;
    }

    public Task<CharacterPanelCalculation> CalculateAsync(CharacterPanelInput input, int? enemyLevel = null,
        bool equipmentScore = true, bool damage = true, CancellationToken cancellationToken = default) =>
        ExecuteAsync<CharacterPanelCalculation>(new
        {
            version = ProtocolVersion, operation = "character", game = GameKey(input.Game), input.Detail,
            input.Recommendation, enemyLevel, equipmentScore, damage,
        }, cancellationToken);

    /// <summary>按排轴中的角色名称或别名传入详情，计算动作次数对应的总伤害。</summary>
    public Task<PanelRotationResult> CalculateRotationAsync(PanelGame game, string rotation,
        IReadOnlyDictionary<string, JsonElement> members, int? enemyLevel = null, CancellationToken cancellationToken = default) =>
        ExecuteAsync<PanelRotationResult>(new
        {
            version = ProtocolVersion, operation = "rotation", game = GameKey(game), rotation, members, enemyLevel,
        }, cancellationToken);

    private async Task<T> ExecuteAsync<T>(object request, CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = Path.Combine(_engineDirectory, "entry.mjs");
        if (!File.Exists(entry)) throw new InvalidOperationException("计算引擎文件缺失，请重新构建或修复安装。");
        var bundled = Path.Combine(_engineDirectory, "runtime", "node.exe");
        var start = new ProcessStartInfo(_nodeExecutable ?? (File.Exists(bundled) ? bundled : "node.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _engineDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        start.Environment.Remove("NODE_OPTIONS");
        start.Environment.Remove("NODE_PATH");
        start.ArgumentList.Add(entry);

        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception error)
        { throw new InvalidOperationException("无法启动面板计算所需的 Node.js 运行时。", error); }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        // 先并行排空输出管道，避免大面板输出阻塞进程。取消时关闭工作进程及其子进程。
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var diagnostics = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(request, Json).AsMemory(), ct).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var response = await output.ConfigureAwait(false);
            var errorOutput = await diagnostics.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"面板计算进程异常退出（{process.ExitCode}）。 {errorOutput.Trim()}");
            var envelope = JsonSerializer.Deserialize<ResultEnvelope<T>>(response, Json);
            if (envelope?.Version != ProtocolVersion)
                throw new InvalidOperationException("面板计算返回了无法识别的协议。");
            return envelope.Result ?? throw new InvalidOperationException(envelope.Error ?? "面板计算未返回结果。");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("面板计算超过 45 秒。");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
    }

    private static string GameKey(PanelGame game) => game switch
    {
        PanelGame.Genshin => "genshin",
        PanelGame.StarRail => "starRail",
        PanelGame.ZenlessZoneZero => "zenlessZoneZero",
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    private sealed record ResultEnvelope<T>(int Version, T? Result, string? Error);
}
