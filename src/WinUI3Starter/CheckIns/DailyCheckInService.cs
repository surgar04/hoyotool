using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using HadalBot.HoYoLab;
using WinUI3Starter.Accounts;

namespace WinUI3Starter.CheckIns;

internal sealed record CheckInRecord(string RoleKey, DailyCheckInState State, DateTimeOffset AttemptedAt, string? Error);
internal sealed record CheckInDay(string AccountId, string LocalDate, string TimeZoneId, CheckInRecord[] Records);
internal sealed record CheckInRoleSnapshot(Game Game, GameRole? Role, DailyCheckInState State, DateTimeOffset? AttemptedAt, string? Error);
internal sealed record CheckInSnapshot(string LocalDate, string TimeZone, bool Due, bool Running, CheckInRoleSnapshot[] Roles);

/// <summary>本机签到服务。应用前台、后台定时任务和补签共用每日持久化记录以及跨进程锁。</summary>
internal sealed class DailyCheckInService(HoyolabAccounts accounts)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string DataRoot = Path.Combine(HoyolabAccounts.DataDirectory, "daily-checkin");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _session;
    private PassportBindingView? _binding;
    private Task _loop = Task.CompletedTask;
    private string _scheduler = "等待注册本机任务";
    internal string SchedulerStatus => _scheduler;
    internal CheckInSnapshot? Snapshot { get; private set; }
    internal event Action? Changed;

    internal void Bind(PassportBindingView binding, bool canRegisterTask)
    {
        _session?.Cancel();
        var previous = _loop;
        var session = new CancellationTokenSource();
        _session = session;
        _binding = binding;
        _loop = LoopAsync(previous, binding, session, canRegisterTask);
    }

    internal async Task UnbindAsync()
    {
        _binding = null;
        _session?.Cancel();
        await _loop;
        // 等待手动刷新释放请求锁，再由主窗口释放 SDK 和凭证库。
        await _gate.WaitAsync();
        _gate.Release();
        Snapshot = null;
    }

    private async Task LoopAsync(Task previous, PassportBindingView binding, CancellationTokenSource session, bool canRegisterTask)
    {
        var ct = session.Token;
        try
        {
            await previous;
            if (canRegisterTask)
                _scheduler = await Task.Run(LocalCheckInTask.Register, ct);
            else
                _scheduler = "开发预览 · 应用运行期间自动签到";
            Changed?.Invoke();
            // 30 秒一次仅判断本地日期与任务状态。真实请求由每日记录和重试间隔限制。
            while (!ct.IsCancellationRequested)
            {
                await ExecuteAsync(binding, force: false, allowBeforeTime: true, ct);
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_session, session)) _session = null;
            session.Dispose();
        }
    }

    internal async Task RefreshAsync()
    {
        if (_binding is not { } binding || _session is not { } session) return;
        try { await ExecuteAsync(binding, force: true, allowBeforeTime: true, session.Token); }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
    }

    /// <summary>Windows 计划任务的无界面入口。仅当用户当前时区已到 05:30 才发送签到请求。</summary>
    internal async Task<bool> RunScheduledAsync(CancellationToken ct)
    {
        TimeZoneInfo.ClearCachedData();
        if (!DailyCheckInPolicy.IsDue(DateTimeOffset.UtcNow, TimeZoneInfo.Local)) return true;
        var binding = await accounts.RestoreAsync(ct);
        return binding is null || await ExecuteAsync(binding, force: false, allowBeforeTime: false, ct);
    }

    private async Task<bool> ExecuteAsync(PassportBindingView binding, bool force, bool allowBeforeTime, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct)) return true;
        try
        {
            TimeZoneInfo.ClearCachedData();
            var zone = TimeZoneInfo.Local;
            var now = DateTimeOffset.UtcNow;
            var day = DailyCheckInPolicy.LocalDay(now, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            bool due = DailyCheckInPolicy.IsDue(now, zone);
            if (!allowBeforeTime && !due) return true;
            string id = binding.Profile.HoyolabId;
            if (id.Length is < 1 or > 32 || !id.All(char.IsAsciiDigit)) return false;
            string directory = Path.Combine(DataRoot, id);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, day + ".json");
            var records = Read(path, id, day);
            using var lease = TryLock(Path.Combine(directory, day + ".lock"));
            if (lease is null)
            {
                // 另一个应用进程或系统任务正在执行，等待它的原子状态文件。
                Publish(binding, day, zone, due, false, records);
                return true;
            }
            records = Read(path, id, day);
            var roles = binding.Roles.DistinctBy(RoleKey).ToArray();
            foreach (var role in roles)
            {
                ct.ThrowIfCancellationRequested();
                now = DateTimeOffset.UtcNow;
                // 遇到本机日期或时区改变，重新进入每日调度，避免把次日响应记入前一天。
                if (DailyCheckInPolicy.LocalDay(now, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != day) break;
                due = DailyCheckInPolicy.IsDue(now, zone);
                var key = RoleKey(role);
                records.TryGetValue(key, out var existing);
                if (!DailyCheckInPolicy.ShouldAttempt(now, zone, existing?.State, existing?.AttemptedAt, force))
                    continue;
                Publish(binding, day, zone, due, true, records, key);
                DailyCheckInState state;
                string? errorMessage = null;
                try
                {
                    state = await accounts.CheckInRoleAsync(binding.AccountNo, role, due, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (HoyolabException error)
                {
                    state = DailyCheckInState.Failed;
                    errorMessage = error.Code is ErrorCode.Expired or ErrorCode.Verification
                        ? "账号需重新验证，请切换账号重新登录。"
                        : $"官方签到暂未完成（{error.Code}{(error.Retcode is { } code ? $" / {code}" : "")}）。";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException or OperationCanceledException)
                {
                    state = DailyCheckInState.Failed;
                    errorMessage = "网络或本地数据暂不可用，稍后重试。";
                }
                records[key] = new(key, state, DateTimeOffset.UtcNow, errorMessage);
                Write(path, new(id, day, zone.Id, records.Values.ToArray()));
                Publish(binding, day, zone, due, false, records);
            }
            Publish(binding, day, zone, due, false, records);
            return !due || roles.All(role => records.TryGetValue(RoleKey(role), out var row) && DailyCheckInPolicy.Complete(row.State));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // 本地日志不可写时仍明确呈现失败状态，下一轮重新尝试。
            var zone = TimeZoneInfo.Local;
            var now = DateTimeOffset.UtcNow;
            Snapshot = new(DailyCheckInPolicy.LocalDay(now, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                zone.DisplayName, DailyCheckInPolicy.IsDue(now, zone), false,
                binding.Roles.Select(role => new CheckInRoleSnapshot(role.Game, role, DailyCheckInState.Failed, now, "无法读取或保存本机签到记录。")).ToArray());
            Changed?.Invoke();
            return false;
        }
        finally { _gate.Release(); }
    }

    private void Publish(PassportBindingView binding, string day, TimeZoneInfo zone, bool due, bool running,
        Dictionary<string, CheckInRecord> records, string? runningKey = null)
    {
        var rows = new List<CheckInRoleSnapshot>();
        foreach (var game in Enum.GetValues<Game>())
        {
            var roles = binding.Roles.Where(role => role.Game == game).DistinctBy(RoleKey).ToArray();
            if (roles.Length == 0) rows.Add(new(game, null, DailyCheckInState.Waiting, null, null));
            foreach (var role in roles)
            {
                var key = RoleKey(role);
                records.TryGetValue(key, out var record);
                rows.Add(new(game, role, key == runningKey ? DailyCheckInState.Running : record?.State ?? DailyCheckInState.Waiting,
                    record?.AttemptedAt, record?.Error));
            }
        }
        var snapshot = new CheckInSnapshot(day, zone.DisplayName, due, running, rows.ToArray());
        // 同一状态无需每 30 秒重复刷新页面，避免无意义的列表动画与重新布局。
        if (Snapshot is { } previous && previous.LocalDate == snapshot.LocalDate && previous.TimeZone == snapshot.TimeZone &&
            previous.Due == snapshot.Due && previous.Running == snapshot.Running && previous.Roles.SequenceEqual(snapshot.Roles)) return;
        Snapshot = snapshot;
        Changed?.Invoke();
    }

    private static string RoleKey(GameRole role) => $"{role.Game}|{role.Region}|{role.Uid}";

    private static Dictionary<string, CheckInRecord> Read(string path, string id, string day)
    {
        try
        {
            if (!File.Exists(path)) return new(StringComparer.Ordinal);
            using var stream = File.OpenRead(path);
            if (stream.Length > 1024 * 1024) return new(StringComparer.Ordinal);
            var record = JsonSerializer.Deserialize<CheckInDay>(stream, Json);
            if (record is null || record.AccountId != id || record.LocalDate != day) return new(StringComparer.Ordinal);
            return record.Records.GroupBy(row => row.RoleKey).ToDictionary(rows => rows.Key, rows => rows.Last(), StringComparer.Ordinal);
        }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    private static FileStream? TryLock(string path)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    private static void Write(string path, CheckInDay day)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(day, Json));
            File.Move(temp, path, true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
