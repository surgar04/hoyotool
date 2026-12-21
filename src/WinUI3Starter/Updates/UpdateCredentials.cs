using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace WinUI3Starter.Updates;

/// <summary>私有仓库授权与游戏账号完全独立。只读令牌由 Windows 当前用户的 DPAPI 保护。</summary>
internal sealed class UpdateCredentials(string directory)
{
    private string TokenPath => Path.Combine(directory, "github-token.dpapi");
    internal bool HasToken => File.Exists(TokenPath);

    internal void Save(string token)
    {
        token = token.Trim();
        if (token.Length is < 10 or > 1024 || token.Any(char.IsWhiteSpace)) throw new UpdateException("请输入有效的 GitHub 访问令牌。");
        Directory.CreateDirectory(directory);
        var plain = Encoding.UTF8.GetBytes(token);
        var temporary = TokenPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
            File.Move(temporary, TokenPath, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal void Clear() => File.Delete(TokenPath);

    internal async Task<string?> ReadAsync(bool useGitCredential, CancellationToken token)
    {
        if (HasToken)
        {
            try
            {
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), null, DataProtectionScope.CurrentUser);
                try { return Encoding.UTF8.GetString(plain); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            catch (CryptographicException) { throw new UpdateException("已保存的 GitHub 令牌无法解密，请重新填写。", authorization: true); }
        }
        if (!useGitCredential) return null;

        // 仅在用户启用本机 Git 登录选项时读取现有凭证；禁止弹窗、命令行输出或额外持久化。
        var start = new ProcessStartInfo("git")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add("-c"); start.ArgumentList.Add("credential.interactive=false");
        start.ArgumentList.Add("credential"); start.ArgumentList.Add("fill");
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "Never";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var process = Process.Start(start) ?? throw new UpdateException("未能启动本机 Git 凭证助手。", authorization: true);
            try
            {
                await process.StandardInput.WriteAsync("protocol=https\nhost=github.com\npath=surgar04/hoyotool.git\n\n");
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var error = process.StandardError.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                await error;
                if (process.ExitCode == 0)
                {
                    foreach (var line in (await output).Split('\n'))
                        if (line.StartsWith("password=", StringComparison.Ordinal) && line.Length > 9) return line[9..].TrimEnd('\r');
                }
                else await output;
            }
            finally
            {
                if (!process.HasExited) try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException ||
                                      error is OperationCanceledException && !token.IsCancellationRequested)
        { /* 安装了 Git 并不代表已经登录，统一给出可操作的授权提示。 */ }
        token.ThrowIfCancellationRequested();
        throw new UpdateException("未读取到本机 GitHub 登录，请先使用 Git 登录或填写只读访问令牌。", authorization: true);
    }
}
