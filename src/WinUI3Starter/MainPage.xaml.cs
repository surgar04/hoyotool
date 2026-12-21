using System.IO;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using HadalBot.HoYoLab;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

public sealed partial class MainPage : Page
{
    private readonly HoyolabAccounts _accounts = ((App)Application.Current).Accounts;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _resendTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Task _pending = Task.CompletedTask;
    private PasswordLoginSession? _session;
    private LoginStep? _step;
    private SessionCredentials? _credentials;
    private DateTimeOffset _resendAt;
    private Control? _feedbackField;
    private bool _sendAfterChallenge;
    private bool _busy;
    private bool _skipRestore;
    private bool _openingHome;
    private string _operation = "读取本机账号";

    public MainPage()
    {
        InitializeComponent();
        _resendTimer.Tick += (_, _) => UpdateActions();
    }

    internal event Action<PassportBindingView>? LoginCompleted;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _skipRestore = e.Parameter is true;
    }

    private void PageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var size = e.NewSize;
        // 窗口变窄时先切换单列表单，避免人物图像被裁到脸部。
        bool compact = size.Width < 760 || size.Width < size.Height;
        VisualStateManager.GoToState(this, compact ? "Compact" : "Desktop", false);
        ArtworkColumn.MaxWidth = size.Height * 0.93;
        FormScroll.MaxWidth = compact ? 390 : Math.Clamp(size.Height * 0.64, 369, 554);
        FormLayout.MinHeight = size.Height;
    }

    private void FormLoaded(object sender, RoutedEventArgs e)
    {
        FormScroll.Loaded -= FormLoaded;
        FormScroll.Focus(FocusState.Programmatic);
        if (_skipRestore) return;
        _pending = RunAsync(async cancellationToken =>
        {
            if (await _accounts.RestoreAsync(cancellationToken) is { } binding)
                OpenHome(binding, cancellationToken);
        });
    }

    private void RevealPassword(object sender, RoutedEventArgs e) =>
        UpdatePasswordVisibility(PasswordInput.PasswordRevealMode != PasswordRevealMode.Visible);

    private void UpdatePasswordVisibility(bool show)
    {
        PasswordInput.PasswordRevealMode = show ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
        RevealGlyph.UriSource = Iconography.AssetUri(show ? "visibility-closed" : "visibility-open");
        string label = show ? "隐藏密码" : "显示密码";
        AutomationProperties.SetName(RevealButton, label);
        ToolTipService.SetToolTip(RevealButton, label);
    }

    private void InputChanged(object sender, RoutedEventArgs e)
    {
        if (Feedback is not null && !_busy)
            Feedback.Visibility = Visibility.Collapsed;
    }

    private void ShowFeedback(string message, Control? field = null)
    {
        Feedback.Text = message;
        Feedback.Visibility = Visibility.Visible;
        Motion.Reveal(Feedback, 0, 5);
        if (field is not null) Motion.Confirm(field);
        _feedbackField = field;
        FrameworkElementAutomationPeer.CreatePeerForElement(Feedback)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async void RequestCode(object sender, RoutedEventArgs e) => await StartActionAsync(sendCode: true);

    private async void SubmitLogin(object sender, RoutedEventArgs e) => await StartActionAsync(sendCode: false);

    private void RestartLogin(object sender, RoutedEventArgs e)
    {
        ResetLogin();
        UpdateActions();
        PasswordInput.Focus(FocusState.Programmatic);
    }

    internal async Task StopLoginAsync()
    {
        _lifetime.Cancel();
        _resendTimer.Stop();
        await _pending;
        _session?.Cancel();
        PasswordInput.Password = "";
        _credentials = null;
        _lifetime.Dispose();
    }

    private Task StartActionAsync(bool sendCode)
    {
        if (_busy || _openingHome || (sendCode && !SendButton.IsEnabled) || _lifetime.IsCancellationRequested)
            return Task.CompletedTask;

        return _pending = RunAsync(cancellationToken => AdvanceAsync(sendCode, cancellationToken));
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        _busy = true;
        UpdateActions();
        try
        {
            await action(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (HoyolabException error)
        {
            if (_lifetime.IsCancellationRequested)
                return;

            bool emailStep = _step?.Status == LoginStatus.EmailVerification;
            string feedback = error.HttpStatus == 429 ? "操作过于频繁，请稍后再试。" : error.Code switch
            {
                ErrorCode.Network => "连接 HoYoLAB 失败，请检查网络后重试。",
                ErrorCode.Expired => "登录会话已过期，请重新发起登录。",
                ErrorCode.Busy => "账号状态已更新或请求仍在处理，请稍后再试。",
                ErrorCode.Storage => "无法保存或读取本机账号，请检查应用数据目录后重试。",
                ErrorCode.Upstream when emailStep && _operation == "提交邮箱验证码" =>
                    "HoYoLAB 未接受本次邮箱验证，请核对验证码或稍后重试。",
                ErrorCode.Upstream or ErrorCode.Response or ErrorCode.Validation or ErrorCode.Verification =>
                    error.Message,
                _ => $"HoYoLAB 操作失败（{error.Code}）。",
            };
            if (error.Code == ErrorCode.Expired || error.HttpStatus is 401 or 403 || _step is null && _credentials is null)
                ResetLogin();

            var codes = new List<string> { error.Code.ToString() };
            if (error.HttpStatus is { } httpStatus)
                codes.Add($"HTTP {httpStatus}");
            if (error.Retcode is { } retcode)
                codes.Add($"retcode {retcode}");
            ShowFeedback($"{_operation} · {feedback}\n{string.Join(" / ", codes)}");
            await HoyolabAccounts.RecordLoginFailureAsync(_operation, error, _lifetime.Token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or SqliteException)
        {
            if (!_lifetime.IsCancellationRequested && !_openingHome)
                ShowFeedback("无法打开或写入本机账号库，请检查权限和密钥文件。");
        }
        finally
        {
            _busy = false;
            if (!_lifetime.IsCancellationRequested)
            {
                UpdateActions();
                if (_feedbackField is { IsEnabled: true } field)
                    field.Focus(FocusState.Programmatic);
            }
            _feedbackField = null;
        }
    }

    private async Task AdvanceAsync(bool sendCode, CancellationToken cancellationToken)
    {
        if (_credentials is not null)
        {
            await SaveBindingAsync(cancellationToken);
            return;
        }

        LoginStep step;
        if (_session is null)
        {
            string email = EmailBox.Text.Trim();
            if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
            {
                ShowFeedback("请输入有效的邮箱地址。", EmailBox);
                return;
            }
            if (PasswordInput.Password.Length == 0)
            {
                ShowFeedback("请输入密码。", PasswordInput);
                return;
            }
            if (Encoding.UTF8.GetByteCount(email) > 245 || Encoding.UTF8.GetByteCount(PasswordInput.Password) > 245)
            {
                ShowFeedback("邮箱或密码太长，请检查是否粘贴了额外内容。");
                return;
            }
            _operation = "邮箱密码登录";
            _session = _accounts.CreateLogin();
            UpdatePasswordVisibility(show: false);
            step = await _session.StartAsync(email, PasswordInput.Password, cancellationToken);
        }
        else if (_step?.Status == LoginStatus.ExchangePending)
        {
            _operation = "重试凭证交换";
            step = await _session.RetryExchangeAsync(cancellationToken);
        }
        else if (_step is { Status: LoginStatus.HumanVerification } challenge)
        {
            step = challenge;
            sendCode = _sendAfterChallenge;
        }
        else if (sendCode)
        {
            _operation = "发送邮箱验证码";
            step = await _session.SendEmailCodeAsync(cancellationToken);
            sendCode = false;
            CodeBox.Text = "";
        }
        else if (_step is { Status: LoginStatus.EmailVerification, EmailSent: true })
        {
            string code = CodeBox.Text.Trim();
            if (code.Length != 6 || !code.All(char.IsAsciiDigit))
            {
                ShowFeedback("请输入邮箱收到的 6 位数字验证码。", CodeBox);
                return;
            }
            _operation = "提交邮箱验证码";
            step = await _session.SubmitEmailCodeAsync(code, cancellationToken);
        }
        else
        {
            ShowFeedback("请先点击「获取验证码」。");
            return;
        }

        await ApplyStepAsync(step, sendCode, cancellationToken);
    }

    private async Task ApplyStepAsync(LoginStep step, bool sendCode, CancellationToken cancellationToken)
    {
        var session = _session!;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _step = step;
            switch (step)
            {
                case { Status: LoginStatus.HumanVerification, ChallengeId: { } id, Widget: { } widget }:
                    _operation = "完成 HoYoLAB 人机验证";
                    _sendAfterChallenge = sendCode;
                    var proof = await HumanVerificationDialog.ShowAsync(XamlRoot, widget, cancellationToken);
                    if (proof is null)
                    {
                        ShowFeedback("验证窗口已关闭。可继续验证，或重新开始登录。");
                        return;
                    }
                    // 提交后本次挑战即被消费。需要继续验证时，SDK 会返回新的步骤。
                    _step = null;
                    step = await session.SubmitHumanVerificationAsync(id, proof, cancellationToken);
                    break;
                case { Status: LoginStatus.EmailVerification }:
                    if (sendCode && !step.EmailSent)
                    {
                        sendCode = false;
                        _operation = "发送邮箱验证码";
                        step = await session.SendEmailCodeAsync(cancellationToken);
                        break;
                    }
                    _resendAt = DateTimeOffset.UtcNow.AddSeconds(step.RetryAfterSeconds);
                    ShowFeedback(step.EmailSent ? "请查收邮箱验证码，再点击「登录」。" : "需要验证邮箱，请点击「获取验证码」。",
                        step.EmailSent ? CodeBox : SendButton);
                    return;
                case { Status: LoginStatus.ExchangePending }:
                    ShowFeedback(step.Message ?? "登录验证已完成，请重试凭证交换。");
                    return;
                case { Status: LoginStatus.Authorized }:
                    _credentials = session.TakeCredentials();
                    _session = null;
                    PasswordInput.Password = "";
                    await SaveBindingAsync(cancellationToken);
                    return;
                default:
                    _step = null;
                    throw new HoyolabException(ErrorCode.Response, "登录步骤缺少必要参数。");
            }
        }
    }

    private async Task SaveBindingAsync(CancellationToken cancellationToken)
    {
        _operation = "保存 HoYoLAB 账号";
        var binding = await _accounts.SaveAsync(_credentials!, cancellationToken);
        ResetLogin(clearPassword: true);
        OpenHome(binding, cancellationToken);
    }

    private void OpenHome(PassportBindingView binding, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _openingHome = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!cancellationToken.IsCancellationRequested)
                LoginCompleted?.Invoke(binding);
        });
    }

    private void ResetLogin(bool clearPassword = false)
    {
        _session?.Cancel();
        _session = null;
        _step = null;
        _credentials = null;
        _resendAt = default;
        _sendAfterChallenge = false;
        UpdatePasswordVisibility(show: false);
        if (clearPassword)
            PasswordInput.Password = "";
        CodeBox.Text = "";
        Feedback.Visibility = Visibility.Collapsed;
    }

    private void UpdateActions()
    {
        bool emailStep = _step?.Status == LoginStatus.EmailVerification;
        int remaining = (int)Math.Ceiling(Math.Max(0, (_resendAt - DateTimeOffset.UtcNow).TotalSeconds));
        EmailBox.IsEnabled = PasswordInput.IsEnabled = RevealButton.IsEnabled =
            !_busy && _session is null && _credentials is null;
        CodeBox.IsEnabled = !_busy && emailStep && _step!.EmailSent;
        SendButton.IsEnabled = !_busy && (_step is null && _credentials is null || emailStep && remaining == 0);
        SendButton.Content = remaining > 0 ? $"{remaining} 秒后重发" : "获取验证码";
        SubmitButton.IsEnabled = !_busy;
        SubmitButton.Content = _busy ? "处理中…" :
            _credentials is not null ? "重试保存账号" : _step?.Status switch
            {
                LoginStatus.HumanVerification => "继续人机验证",
                LoginStatus.ExchangePending => "重试凭证交换",
                _ => "登录",
            };
        RestartButton.Visibility = !_busy && (_session is not null || _credentials is not null)
            ? Visibility.Visible : Visibility.Collapsed;
        if (remaining > 0 && emailStep)
            _resendTimer.Start();
        else
            _resendTimer.Stop();
    }

    private async void FieldKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await StartActionAsync(sendCode: false);
        }
    }
}
