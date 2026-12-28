using System.Windows;
using System.Windows.Input;
using VTrack.Archive;
using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Ui;

namespace VTrack;
public partial class MainWindow
{
    bool editingKey, registered, keyConflict;
    long lastShortcutScreen = -10000, retryShortcutAt;
    Task? sendingSelection;
    string? lastManualResult;
    sealed record Notice(int Profile, string Title, string Text, long Until, bool ResultOnly);
    Notice? notice;

    static string ShortcutLabel(Preferences cfg)
    {
        var mods = (ModifierKeys)cfg.SelectionModifiers;
        return (mods.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
            (mods.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") +
            (mods.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") +
            KeyInterop.KeyFromVirtualKey(cfg.SelectionKey);
    }
    void EditShortcut(object sender,RoutedEventArgs e)
    {
        ReleaseShortcut();
        ShortcutButton.Focus();
        editingKey = true;
        ShortcutButton.Content = "키 입력 · Esc 취소";
    }
    void CancelShortcut(object sender,KeyboardFocusChangedEventArgs e)
    {
        editingKey = false;
        ShortcutButton.Content = ShortcutLabel(preferences);
    }
    void ResetShortcut(object sender,RoutedEventArgs e) => ChangeShortcut(0x2D,0);
    void CaptureShortcut(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (e.IsRepeat || key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        editingKey = false;
        ShortcutButton.Content = ShortcutLabel(preferences);
        if (key == Key.Escape) return;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || Keyboard.Modifiers.HasFlag(ModifierKeys.Windows) || key == Key.F12)
        {
            Notify("Windows 예약 키입니다. 다른 키나 Ctrl·Shift·Alt 조합을 사용해 주세요.");
            return;
        }
        ChangeShortcut(vk,(int)Keyboard.Modifiers);
    }
    void ChangeShortcut(int vk,int mods)
    {
        ReleaseShortcut();
        if (!Desktop.RegisterSelection(handle,mods,vk))
        {
            Notify("다른 앱 또는 Windows에서 사용 중인 단축키입니다. 기존 설정을 유지합니다.");
            return;
        }
        Desktop.ReleaseSelection(handle);
        Save(preferences with { SelectionKey = vk, SelectionModifiers = mods });
        ShortcutButton.Content = ShortcutLabel(preferences);
    }
    void ReleaseShortcut()
    {
        if (registered) Desktop.ReleaseSelection(handle);
        registered = keyConflict = false;
    }
    internal static bool CanBind(Feed feed, int key, long sinceSupported) =>
        feed.ShortcutScreen || feed.Layout.Kind == Screen.Other && !feed.InPlay &&
        (key == 0x2D || sinceSupported < 650 || feed.Width is > 0 and < 1280 || feed.Height is > 0 and < 720);

    void UpdateShortcut()
    {
        if (test) return;
        var cfg = preferences;
        long now = Environment.TickCount64;
        if (lastFeed is { ShortcutScreen:true }) lastShortcutScreen = now;
        if (editingKey || editAccount || cfg.Profile <= 0 ||
            lastFeed is not { } feed || feed.Hwnd == 0 || Desktop.GetForegroundWindow() != feed.Hwnd ||
            !CanBind(feed,cfg.SelectionKey,now-lastShortcutScreen))
        {
            ReleaseShortcut();
            return;
        }
        if (registered || keyConflict && now < retryShortcutAt) return;
        registered = Desktop.RegisterSelection(handle,cfg.SelectionModifiers,cfg.SelectionKey);
        if (!registered)
        {
            retryShortcutAt = now+2000;
            if (!keyConflict) ShowNotice("단축키 사용 불가",$"{ShortcutLabel(cfg)} 키가 이미 사용 중입니다. 설정에서 기록 전송 단축키를 변경해 주세요.");
        }
        keyConflict = !registered;
    }
    IntPtr ShortcutHook(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if (!Desktop.IsSelectionKey(msg,wParam) || !registered) return IntPtr.Zero;
        handled = true;
        if (!closing && !editAccount && lastFeed is { } f &&
            f.Hwnd == Desktop.GetForegroundWindow())
        {
            if (sendingSelection?.IsCompleted == false)
                ShowNotice("기록 처리 중","앞서 요청한 기록을 확인하고 있습니다. 중복 전송하지 않습니다.");
            else sendingSelection = SubmitSelection(f,preferences);
        }
        return IntPtr.Zero;
    }

    async Task SubmitSelection(Feed frame, Preferences cfg)
    {
        var ct = lifetime.Token;
        try
        {
            ShowNotice("기록 확인 중","현재 화면을 잠시 유지해 주세요.");
            var score = await loop.ScanSelection(frame.Hwnd,cfg.Profile,ct,frame.Layout.Kind);
            if (closing || cfg.Profile != preferences.Profile) return;
            if (score.Automatic)
            {
                var saved = store.Get(score.ResultId!);
                if (saved != null && saved.Play.Profile == cfg.Profile && ResultStatus.Allowed(saved))
                {
                    AppNotice("이미 인식한 결과",score.Detail + " · " + saved.Status);
                    notice = null;
                    result.Saved(saved,Environment.TickCount64,preferences.OverlaySeconds);
                    DrawOverlay();
                }
                else ShowNotice("이미 인식한 결과", "같은 판을 다시 전송하지 않았습니다. 플레이 기록에서 등록 상태를 확인해 주세요.");
                return;
            }
            if (score.ResultId != null && score.ResultId == lastManualResult)
            {
                ShowNotice("이미 전송한 결과",score.Detail);
                return;
            }
            await network.WaitAsync(ct);
            bool updated;
            try
            {
                if (cfg.Profile != preferences.Profile || editAccount ||
                    Desktop.GetForegroundWindow() != frame.Hwnd || score.Rewind && !preferences.SaveRewind ||
                    score.ResultId != null && cfg.GameNick != preferences.GameNick)
                    throw new InvalidDataException("게임 창이나 설정이 변경되어 등록을 취소했습니다.");
                ShowNotice("V-ARCHIVE 전송 중",score.Detail,30);
                updated = await sync.SendSelection(score,cfg,catalog,ct);
                if (score.ResultId != null) lastManualResult = score.ResultId;
            }
            finally { network.Release(); }
            if (!closing && cfg.Profile == preferences.Profile)
                ShowNotice(updated ? "V-ARCHIVE 갱신 완료" : "V-ARCHIVE 미갱신",score.Detail);
        }
        catch (Exception e)
        {
            if (!closing && cfg.Profile == preferences.Profile) ShowNotice("기록 전송 실패",Sync.SafeError(e));
        }
    }

    internal void ShowNotice(string title,string text,int seconds = 8,bool resultOnly = false,Play? play = null)
    {
        if (editAccount || closing) return;
        AppNotice(title,text,play);
        if (!preferences.ShowOverlay) return;
        notice = new(preferences.Profile,title,text,Environment.TickCount64 + seconds*1000L,resultOnly);
        DrawOverlay();
    }
}
