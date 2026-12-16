using System.IO;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using HadalBot.HoYoLab;
using WinUI3Starter.Calculations;

namespace WinUI3Starter.Accounts;

/// <summary>管理本机绑定账号，按需打开由当前 Windows 用户保护的凭证库。</summary>
internal sealed class HoyolabAccounts : IDisposable
{
    private const string OwnerId = "local-profile";
    private static readonly JsonSerializerOptions ReportFormat = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };
    private readonly HoyolabSdk _sdk = new();
    private HomeOverviewClient? _overview;
    private SqlitePassportStore? _store;
    private LumiPassport? _passport;

    internal static string DataDirectory { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HoYoTool");
    internal static string LoginReportPath => Path.Combine(DataDirectory, "hoyolab-login.json");

    internal PasswordLoginSession CreateLogin() => _sdk.CreatePasswordLogin();

    internal async Task<PassportBindingView?> RestoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(Path.Combine(DataDirectory, "hoyolab.sqlite")))
            return null;

        var accounts = await GetPassport().ListAsync(OwnerId, cancellationToken);
        return accounts.FirstOrDefault(account => account.Active);
    }

    internal Task<PassportBindingView> SaveAsync(SessionCredentials credentials, CancellationToken cancellationToken) =>
        GetPassport().FinishBindingAsync(OwnerId, credentials, cancellationToken);

    internal async Task<HomeOverview> ReadOverviewAsync(int accountNo, CancellationToken cancellationToken)
    {
        var client = _overview ??= new(_sdk);
        var account = await GetPassport().AccountForRequestAsync(OwnerId, accountNo, cancellationToken);
        return await client.ReadAsync(account, cancellationToken);
    }

    internal async Task<CharacterRoster> ReadCharacterRosterAsync(int accountNo, Game game, CancellationToken cancellationToken)
    {
        var client = _overview ??= new(_sdk);
        var account = await GetPassport().AccountForRequestAsync(OwnerId, accountNo, cancellationToken);
        return await client.ReadRosterAsync(account, game, cancellationToken);
    }

    /// <summary>按正式账号读取某个已拥有角色的面板详情，转换为独立计算引擎的输入。</summary>
    internal async Task<CharacterPanelInput> ReadCharacterPanelAsync(int accountNo, Game game, string characterId,
        CancellationToken cancellationToken)
    {
        var client = _overview ??= new(_sdk);
        var account = await GetPassport().AccountForRequestAsync(OwnerId, accountNo, cancellationToken);
        return await client.ReadCharacterPanelAsync(account, game, characterId, cancellationToken);
    }

    internal static Task WriteLoginReportAsync(PassportBindingView binding, CancellationToken cancellationToken)
    {
        var status = binding.CredentialStatus;
        var report = new
        {
            schemaVersion = 1,
            status = "bound",
            account = new
            {
                hoyolabId = binding.Profile.HoyolabId,
                nickname = binding.Profile.Nickname,
                accountNo = binding.AccountNo,
                roleCount = binding.Roles.Count,
                boundAt = binding.BoundAt.ToUniversalTime(),
            },
            credentials = new
            {
                storage = "encryptedSQLite",
                presence = new { sToken = status.Stoken, lToken = status.Ltoken, cookieToken = status.CookieToken },
                lastSuccessfulExchangeAt = status.ExchangedAt?.ToUniversalTime(),
            },
        };

        return WriteJsonAsync(LoginReportPath, report, cancellationToken);
    }

    internal static async Task RecordLoginFailureAsync(string operation, HoyolabException error,
        CancellationToken cancellationToken)
    {
        var diagnostic = new
        {
            at = DateTimeOffset.UtcNow,
            operation,
            errorCode = error.Code.ToString(),
            httpStatus = error.HttpStatus,
            retcode = error.Retcode,
            // SDK 的错误文案由固定文本和数字状态码组成。
            message = error.Message,
        };
        try
        {
            Directory.CreateDirectory(DataDirectory);
            await WriteJsonAsync(Path.Combine(DataDirectory, "hoyolab-last-error.json"), diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException ||
                                        failure is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            // 诊断文件写入失败不应覆盖已经显示的登录错误。
        }
    }

    private static async Task WriteJsonAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(stream, value, ReportFormat, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private LumiPassport GetPassport()
    {
        if (_passport is not null)
            return _passport;

        Directory.CreateDirectory(DataDirectory);
        var databasePath = Path.Combine(DataDirectory, "hoyolab.sqlite");
        var keyPath = Path.Combine(DataDirectory, "hoyolab.key.dpapi");
        var key = LoadKey(keyPath, databasePath);
        try
        {
            _store = new SqlitePassportStore(databasePath, key);
            _passport = _sdk.CreatePassport(_store);
            return _passport;
        }
        finally
        {
            // SQLite 存储实例会复制密钥，立即清理调用方的明文缓冲区。
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] LoadKey(string keyPath, string databasePath)
    {
        if (File.Exists(keyPath))
            return ReadKey(keyPath);
        if (File.Exists(databasePath))
            return ReadKey(keyPath);

        var key = RandomNumberGenerator.GetBytes(32);
        var temporaryPath = keyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var encrypted = ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            try
            {
                File.Move(temporaryPath, keyPath);
                return key;
            }
            catch (IOException) when (File.Exists(keyPath))
            {
                CryptographicOperations.ZeroMemory(key);
                return ReadKey(keyPath);
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static byte[] ReadKey(string keyPath)
    {
        var key = ProtectedData.Unprotect(File.ReadAllBytes(keyPath), null, DataProtectionScope.CurrentUser);
        if (key.Length == 32)
            return key;

        CryptographicOperations.ZeroMemory(key);
        throw new CryptographicException("账号数据库密钥无效。");
    }

    public void Dispose()
    {
        _overview?.Dispose();
        try { _store?.Dispose(); }
        finally { _sdk.Dispose(); }
    }
}
