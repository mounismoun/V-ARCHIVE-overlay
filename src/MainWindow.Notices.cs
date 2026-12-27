using System.Windows;
using System.Windows.Controls;

namespace VTrack;

public partial class MainWindow
{
    enum ActionKind { None, Account, Nickname, Catalog, Capture, Shortcut, Review }

    static ActionKind NextStep(string message,Play? play = null)
    {
        if (message.Contains("인증") || message.Contains("account.txt")) return ActionKind.Account;
        if (play?.Conflict == true) return ActionKind.Catalog;
        if (message.Contains("닉네임") || play is { Battle:true, IdentitySeen:false }) return ActionKind.Nickname;
        if (message.Contains("재킷") || message.Contains("곡 DB")) return ActionKind.Catalog;
        if (message.Contains("캡처 방식") || message.Contains("게임 화면에 연결")) return ActionKind.Capture;
        if (message.Contains("단축키")) return ActionKind.Shortcut;
        return ActionKind.None;
    }

    static void SetAction(Button button,ActionKind action)
    {
        button.Tag = action;
        button.Content = action switch
        {
            ActionKind.Account => "인증 파일 교체",
            ActionKind.Nickname => "닉네임 설정",
            ActionKind.Catalog => "곡 DB·재킷 갱신",
            ActionKind.Capture => "캡처 방식 확인",
            ActionKind.Shortcut => "단축키 설정",
            ActionKind.Review => "검토함 열기",
            _ => ""
        };
        button.Visibility = ShowWhen(action != ActionKind.None);
    }

    void GoToSetting(FrameworkElement control)
    {
        SettingsTab.IsChecked = true;
        Settings.UpdateLayout();
        control.BringIntoView();
        control.Focus();
    }

    void ResolveIssue(object sender,RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ActionKind action }) return;
        if (sender == NoticeAction) HideNotice(sender,e);
        switch (action)
        {
            case ActionKind.Account: ReplaceAccount(sender,e); break;
            case ActionKind.Nickname: GoToSetting(PinSwitch); break;
            case ActionKind.Capture: GoToSetting(CaptureMethod); break;
            case ActionKind.Shortcut: GoToSetting(ShortcutButton); break;
            case ActionKind.Catalog:
                GoToSetting(RefreshCatalog);
                if (RefreshCatalog.IsEnabled) RefreshSongs(sender,e);
                break;
            case ActionKind.Review: ReviewTab.IsChecked = true; break;
        }
    }
    void HideNotice(object sender,RoutedEventArgs e) => NoticeBar.Visibility = Visibility.Collapsed;

    void AppNotice(string title,string message,Play? play = null)
    {
        var action = play == null && !title.Contains("실패") && !title.Contains("확인 필요") && !title.Contains("사용 불가")
            ? ActionKind.None : NextStep(message,play);
        if (action == ActionKind.None && play != null) action = ActionKind.Review;
        SetAction(NoticeAction,action);
        NoticeText.Text = title + "   ·   " + message;
        NoticeBar.Visibility = Visibility.Visible;
    }
}
