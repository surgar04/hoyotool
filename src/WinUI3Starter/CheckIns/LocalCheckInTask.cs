using System.IO;
using System.Security.Principal;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WinUI3Starter.CheckIns;

/// <summary>由当前 Windows 用户注册计划任务；每天本地 05:30、用户登录及迟到触发均使用无界面入口。</summary>
internal static class LocalCheckInTask
{
    internal static string Register()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.Name;
            var sid = identity.User?.Value ?? throw new InvalidOperationException("无法识别当前 Windows 用户。");
            string executable = Path.Combine(AppContext.BaseDirectory, "WinUI3Starter.exe");
            if (!File.Exists(executable)) throw new IOException("应用入口不存在。");
            var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("计划任务服务不可用。");
            dynamic scheduler = Activator.CreateInstance(type)!;
            scheduler.Connect();
            dynamic folder = scheduler.GetFolder("\\");
            dynamic definition = scheduler.NewTask(0);
            definition.RegistrationInfo.Description = "HoYoTool 国际服游戏本地自动签到。每日 05:30 以及当前用户登录后补签。";
            definition.Principal.UserId = user;
            definition.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN：沿用当前用户，不保存 Windows 密码。
            definition.Principal.RunLevel = 0;
            dynamic settings = definition.Settings;
            settings.Enabled = true;
            settings.StartWhenAvailable = true;
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            settings.WakeToRun = false;
            settings.ExecutionTimeLimit = "PT5M";
            settings.MultipleInstances = 2; // TASK_INSTANCES_IGNORE_NEW
            settings.RestartInterval = "PT15M";
            settings.RestartCount = 4;

            // 无时区后缀的本地时间由 Windows 计划任务服务解释；时区变更后仍按本地 05:30 触发。
            dynamic daily = definition.Triggers.Create(2);
            daily.StartBoundary = DateTime.Today.AddHours(5).AddMinutes(30).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            daily.DaysInterval = 1;
            daily.Enabled = true;
            dynamic logon = definition.Triggers.Create(9);
            logon.UserId = user;
            logon.Enabled = true;
            dynamic action = definition.Actions.Create(0);
            action.Path = executable;
            action.Arguments = "--daily-checkin";
            action.WorkingDirectory = AppContext.BaseDirectory;
            folder.RegisterTaskDefinition("HoYoTool.DailyCheckIn-" + sid, definition, 6, user, null, 3, null);
            return "本机计划任务已启用 · 用户登录后自动补签";
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return "系统任务未注册 · 打开应用后仍可自动补签";
        }
    }
}
