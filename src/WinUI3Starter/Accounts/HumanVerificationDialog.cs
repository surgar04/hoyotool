using System.IO;
using System.Text.Json;
using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace WinUI3Starter.Accounts;

internal static class HumanVerificationDialog
{
    private const string Host = "verification.hoyotool.invalid";
    private const string PageUri = "https://" + Host + "/index.html";
    private const int RuntimeNotFound = unchecked((int)0x80070002);

    internal static async Task<HumanVerificationProof?> ShowAsync(
        XamlRoot root, VerificationWidget widget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var browser = new WebView2
        {
            Width = Math.Clamp(root.Size.Width - 92, 250, 450),
            Height = Math.Clamp(root.Size.Height - 160, 200, 365),
        };
        var status = new TextBlock
        {
            Text = "正在打开验证页面…",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = browser.Width,
        };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(status);
        content.Children.Add(browser);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "人机验证",
            Content = content,
            CloseButtonText = "取消",
        };
        bool closed = false;
        bool configured = false;
        HumanVerificationProof? proof = null;

        void ShowError(string message)
        {
            status.Text = message;
            status.Visibility = Visibility.Visible;
            browser.Visibility = Visibility.Collapsed;
            dialog.CloseButtonText = "关闭";
        }

        dialog.Closed += (_, _) => closed = true;
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var environment = await CoreWebView2Environment.CreateWithOptionsAsync(
                    null, Path.Combine(HoyolabAccounts.DataDirectory, "VerificationWebView"), null);
                if (closed || cancellationToken.IsCancellationRequested)
                    return;
                await browser.EnsureCoreWebView2Async(environment);
                if (closed || cancellationToken.IsCancellationRequested)
                    return;

                var core = browser.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.SetVirtualHostNameToFolderMapping(Host,
                    Path.Combine(AppContext.BaseDirectory, "Assets", "Verification"), CoreWebView2HostResourceAccessKind.Deny);
                core.NavigationStarting += (_, args) => args.Cancel = args.Uri != PageUri;
                core.FrameNavigationStarting += (_, args) =>
                    args.Cancel = args.Uri != "about:blank" && !IsProviderUri(args.Uri);
                core.NewWindowRequested += (_, args) => args.Handled = true;
                core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
                core.DownloadStarting += (_, args) => args.Cancel = true;
                core.WebMessageReceived += (_, args) =>
                {
                    if (closed || cancellationToken.IsCancellationRequested || proof is not null ||
                        args.Source != PageUri || core.Source != PageUri)
                        return;
                    string message = args.WebMessageAsJson;
                    if (message == "\"page-ready\"" && !configured)
                    {
                        configured = true;
                        status.Text = "正在加载极验验证组件…";
                        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                        {
                            version = widget.Version == VerificationVersion.V3 ? 3 : 4,
                            captchaId = widget.CaptchaId,
                            challenge = widget.Challenge,
                            apiServer = IsProviderUri("https://" + widget.ApiServer)
                                ? widget.ApiServer : "api-na.geetest.com",
                            riskType = widget.RiskType,
                        }));
                    }
                    else if (configured && message == "\"widget-ready\"")
                        status.Visibility = Visibility.Collapsed;
                    else if (configured && message == "\"widget-error\"")
                        ShowError("极验验证组件加载失败，请关闭弹窗后重试。");
                    else if (configured && ParseProof(message, widget.Version) is { } result)
                    {
                        proof = result;
                        dialog.Hide();
                    }
                };
                core.NavigationCompleted += (_, args) =>
                {
                    if (!closed && !cancellationToken.IsCancellationRequested && !args.IsSuccess)
                        ShowError("无法打开验证页面，请关闭弹窗后重试。");
                };
                core.Navigate(PageUri);
            }
            catch (Exception) when (closed || cancellationToken.IsCancellationRequested) { }
            catch (Exception error) when (error.HResult == RuntimeNotFound)
            {
                ShowError("此电脑缺少 Microsoft Edge WebView2 运行时。安装后可重新发起登录。");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                ShowError("无法启动验证窗口，请关闭弹窗后重试。");
            }
        };

        using var cancellation = cancellationToken.Register(() =>
            browser.DispatcherQueue.TryEnqueue(() =>
            {
                if (!closed)
                    dialog.Hide();
            }));
        try
        {
            await dialog.ShowAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return proof;
        }
        finally
        {
            closed = true;
            browser.Close();
        }
    }

    private static bool IsProviderUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host.EndsWith(".geetest.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".geevisit.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".gsensebot.com", StringComparison.OrdinalIgnoreCase));

    private static HumanVerificationProof? ParseProof(string json, VerificationVersion version)
    {
        if (json.Length > 32768)
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var result = document.RootElement;
            if (result.ValueKind != JsonValueKind.Object)
                return null;
            if (version == VerificationVersion.V3)
                return ReadField(result, "geetest_challenge") is { } challenge &&
                       ReadField(result, "geetest_validate") is { } validate &&
                       ReadField(result, "geetest_seccode") is { } seccode
                    ? new(GeetestChallenge: challenge, GeetestValidate: validate, GeetestSeccode: seccode) : null;

            return ReadField(result, "lot_number") is { } lot &&
                   ReadField(result, "pass_token") is { } pass &&
                   ReadField(result, "gen_time") is { } time &&
                   ReadField(result, "captcha_output") is { } output
                ? new(LotNumber: lot, PassToken: pass, GenTime: time, CaptchaOutput: output) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadField(JsonElement result, string name)
    {
        if (!result.TryGetProperty(name, out var field))
            return null;
        var value = field.ValueKind switch
        {
            JsonValueKind.String => field.GetString(),
            JsonValueKind.Number when name == "gen_time" => field.GetRawText(),
            _ => null,
        };
        return value is { Length: > 0 and <= 4096 } && value.All(ch => ch is >= '!' and <= '~') ? value : null;
    }
}
