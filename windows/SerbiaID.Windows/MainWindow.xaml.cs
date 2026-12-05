using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SerbiaID;

public partial class MainWindow : Window
{
    private readonly PcscService _pc = new();
    private readonly AppSettings _cfg = AppSettings.Load();
    private PersonalData _personal;
    private TokenInfo _token;
    private SigStatus _sig;
    private UpdateInfo _update;
    private List<string> _readers = new();
    private bool _revealAll;     // one global eye: show / hide all sensitive fields
    private bool _loading = true, _cardPresent, _busy, _demo;
    private string _demoKind = "card";      // which demo card the Settings switches show: card | health | vehicle
    private DateTime _lastActivity = DateTime.Now;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(15) };

    private static readonly string[] Sensitive = { "jmbg", "address", "docNumber", "docSerial" };

    public MainWindow()
    {
        InitializeComponent();
        _cfg.Lang ??= AppSettings.InstallerLang();
        if (_cfg.Lang != null && Enum.TryParse<Lang>(_cfg.Lang, out var l)) Loc.Current = l;
        Theme.Apply(_cfg.Theme);
        RestoreWindow();

        BuildLanguagePicker();
        for (int i = 0; i < 3; i++) CmbTheme.Items.Add("");
        CmbTheme.SelectedIndex = _cfg.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        ChkMask.IsChecked = _cfg.MaskSensitive; ChkPrintJmbg.IsChecked = _cfg.PrintJmbg;
        ChkAutoRead.IsChecked = _cfg.AutoRead; ChkAutoUpdate.IsChecked = _cfg.AutoUpdate;
        TxtAutoHide.Text = _cfg.AutoHideMinutes.ToString();
        Tabs.SelectedIndex = Compat.Clamp(_cfg.Tab, 0, Tabs.Items.Count - 1);
        _loading = false;

        ApplyLanguage();
        Refresh();
        _poll.Tick += (_, _) => Poll(); _poll.Start();
        _idle.Tick += (_, _) => CheckIdle(); _idle.Start();
        PreviewMouseMove += (_, _) => _lastActivity = DateTime.Now;
        PreviewKeyDown += (_, _) => _lastActivity = DateTime.Now;
        PreviewMouseDown += (_, _) => _lastActivity = DateTime.Now;
        Loaded += async (_, _) => { if (_cfg.AutoUpdate && !_demo) await AutoCheckUpdateAsync(); };
    }

    /// A language in the picker: its flag (a picture: Windows has no flag emoji) and its name (in the language of the interface, so it changes with it).
    private sealed class LangEntry : System.ComponentModel.INotifyPropertyChanged
    {
        private string _name;
        public string Name { get { return _name; } set { _name = value; if (PropertyChanged != null) PropertyChanged(this, new System.ComponentModel.PropertyChangedEventArgs("Name")); } }
        public ImageSource Flag { get; set; }
        public Lang Lang { get; set; }
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    /// The picker as on the site: Serbian (Latin, Cyrillic), a divider, then the other languages alphabetically.
    private void BuildLanguagePicker()
    {
        for (int i = 0; i < Loc.PickerOrder.Length; i++)
        {
            if (i == Loc.PickerTop) CmbLang.Items.Add(new Separator());
            var lang = Loc.PickerOrder[i];
            ImageSource flag = null;
            try { flag = new BitmapImage(new Uri("pack://application:,,,/Flags/" + Loc.FlagFile(lang) + ".png", UriKind.Absolute)); } catch { }
            CmbLang.Items.Add(new LangEntry { Flag = flag, Lang = lang });
        }
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Flag"));
        img.SetValue(FrameworkElement.WidthProperty, 24.0);
        img.SetValue(FrameworkElement.HeightProperty, 16.0);
        img.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        img.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        var txt = new FrameworkElementFactory(typeof(TextBlock));
        txt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        txt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(img); row.AppendChild(txt);
        CmbLang.ItemTemplate = new DataTemplate { VisualTree = row };
        UpdateLanguageNames();
    }

    /// Writes the names of the languages in the current language of the interface and selects the current one.
    private void UpdateLanguageNames()
    {
        var names = Loc.PickerNames();
        var was = _loading; _loading = true;
        foreach (var item in CmbLang.Items)
        {
            var e = item as LangEntry;
            if (e != null) e.Name = names[Array.IndexOf(Loc.PickerOrder, e.Lang)];
        }
        var pos = Array.IndexOf(Loc.PickerOrder, Loc.Current);
        CmbLang.SelectedIndex = pos + (pos >= Loc.PickerTop ? 1 : 0);      // the divider takes one index
        _loading = was;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_demo)
        {
            _cfg.Tab = Tabs.SelectedIndex;
            if (WindowState == WindowState.Normal) { _cfg.WindowWidth = Width; _cfg.WindowHeight = Height; _cfg.WindowLeft = Left; _cfg.WindowTop = Top; }
            _cfg.Save();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e) { _poll.Stop(); _idle.Stop(); _pc.Dispose(); base.OnClosed(e); }

    private void RestoreWindow()
    {
        if (_cfg.WindowWidth >= MinWidth && _cfg.WindowHeight >= MinHeight) { Width = _cfg.WindowWidth; Height = _cfg.WindowHeight; }
        if (!double.IsNaN(_cfg.WindowLeft) && !double.IsNaN(_cfg.WindowTop) &&
            _cfg.WindowLeft > SystemParameters.VirtualScreenLeft - 50 && _cfg.WindowLeft < SystemParameters.VirtualScreenWidth - 100 &&
            _cfg.WindowTop > SystemParameters.VirtualScreenTop - 10 && _cfg.WindowTop < SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual; Left = _cfg.WindowLeft; Top = _cfg.WindowTop;
        }
    }

    private string Reader => CmbReader.SelectedItem as string;
    private Brush B(string key) => (Brush)FindResource(key);

    // ---------- small UI helpers ----------
    private void SetPill(Border pill, TextBlock label, string text, string fg, string bg)
    {
        label.Text = text; label.Foreground = B(fg); pill.Background = B(bg); pill.Visibility = Visibility.Visible;
    }

    internal static TextBlock Glyph(string g, double size = 15) => new TextBlock
    {
        Text = Icons.Map(g), FontFamily = Icons.Font, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
    };

    private static void SetBtn(Button b, string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Glyph(glyph); g.Width = 20; g.TextAlignment = TextAlignment.Center; g.Margin = new Thickness(0, 0, 8, 0);
        sp.Children.Add(g);
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        b.Content = sp;
        AutomationProperties.SetName(b, text);
    }

    private Button IconBtn(string glyph, string tip)
    {
        var b = new Button { Style = (Style)FindResource("IconButton"), Content = Glyph(glyph, 14), ToolTip = tip, Margin = new Thickness(2, 0, 0, 0) };
        AutomationProperties.SetName(b, tip);
        return b;
    }

    private void Flash(Button b)
    {
        var old = b.Content; b.Content = Glyph("", 14);
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => { t.Stop(); b.Content = old; }; t.Start();
    }

    private void Tabs_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        // SelectionChanged bubbles up from the combo boxes inside the tabs too
        if (!ReferenceEquals(e.OriginalSource, Tabs) || _loading) return;
        if (Tabs.SelectedContent is FrameworkElement page) Fx.FadeIn(page, 6, 180);
    }

    // ---------- language ----------
    private void Lang_Changed(object s, SelectionChangedEventArgs e)
    {
        var picked = CmbLang.SelectedItem as LangEntry;
        if (_loading || picked == null) return;
        Loc.Current = picked.Lang;
        _cfg.Lang = Loc.Current.ToString(); _cfg.Save();
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        Title = Loc.T("appTitle");
        UpdateLanguageNames();
        LblBrand.Text = Loc.T("appTitle"); LblBrandSub.Text = Loc.T("brandSub");
        BtnRefresh.Content = Glyph("", 15); BtnRefresh.ToolTip = Loc.T("refresh"); AutomationProperties.SetName(BtnRefresh, Loc.T("refresh"));
        SetBtn(BtnRead, "", Loc.T("readCard"));
        SetBtn(BtnReadBig, "", Loc.T("readCard"));
        SetBtn(BtnPrint, "", Loc.T("printCard"));
        SetBtn(BtnPdf, "", Loc.T("savePdf"));
        SetBtn(BtnVerify, "", Loc.T("verifySignature"));
        SetBtn(BtnMore, "", Loc.T("more"));
        SetBtn(BtnReadToken, "", Loc.T("readToken"));
        SetBtn(BtnChangePin, "\uE72E", Loc.T("changePin"));
        SetBtn(BtnUnblockPin, "\uE785", Loc.T("unblockPin"));
        SetBtn(BtnSignFile, "\uE70F", Loc.T("signFile"));
        SetBtn(BtnLoginEu, "\uE77B", Loc.T("loginEuprava"));
        SetBtn(BtnSetupBrowser, "\uE72E", Loc.T("setupBrowser"));
        SetBtn(BtnFeedback, "\uE70F", Loc.T("betaReport"));
        SetBtn(BtnCopyLogs, "\uE8C8", Loc.T("copyLogs")); LblCopyLogsHint.Text = Loc.T("copyLogsHint");
        LblCheckTitle.Text = Loc.T("chkTitle");
        BtnCheckClose.Content = Glyph("\uE711", 12);
        ChkDemoCard.Content = Loc.T("demoCard"); ChkDemoHealth.Content = Loc.T("demoHealth"); ChkDemoVehicle.Content = Loc.T("demoVehicle"); LblDemoHint.Text = Loc.T("demoHint");
        PnlCheck.Visibility = Visibility.Collapsed;
        SetBtn(BtnCheckUpdates, "", Loc.T("checkUpdates"));
        BtnWhatsNew.Content = Loc.T("whatsNew"); BtnReaderHelp.Content = Loc.T("readerHelp");
        SetBtn(BtnUpdate, "", Loc.T("updateNow"));
        BtnProblemClose.Content = Glyph("", 12); AutomationProperties.SetName(BtnProblemClose, Loc.T("close"));
        TabPersonal.Header = Loc.T("tabPersonal");
        TabToken.Header = Loc.T("tabToken");
        ApplyVehicleLanguage();
        TabSettings.Header = Loc.T("tabSettings");
        TabAbout.Header = Loc.T("tabAbout");
        LblCerts.Text = Loc.T("certificates");
        LblAboutTitle.Text = Loc.T("appTitle");
        LblAboutText.Text = Loc.T("aboutText");
        LblVersion.Text = $"{Loc.T("version")} {Updater.CurrentText}";
        LblSetLang.Text = Loc.T("language");
        LblSetAppearance.Text = Loc.T("setAppearance"); LblSetTheme.Text = Loc.T("setTheme");
        LblSetPrivacy.Text = Loc.T("setPrivacy"); LblSetBehavior.Text = Loc.T("setBehavior");
        ChkMask.Content = Loc.T("setMask"); ChkPrintJmbg.Content = Loc.T("setPrintJmbg");
        LblSetBrowser.Text = Loc.T("setBrowser");
        LblBrowserHint.Text = Loc.T("browserHint");
        BtnDriverInstall.Content = Loc.T("driverInstall"); BtnDriverRemove.Content = Loc.T("driverRemove");
        BtnFirefoxFix.Content = Loc.T("firefoxFix");
        UpdateDriverStatus();
        UpdateFirefoxStatus();
        ChkAutoRead.Content = Loc.T("setAutoRead"); ChkAutoUpdate.Content = Loc.T("setAutoUpdate");
        LblSetAutoHide.Text = Loc.T("setAutoHide");
        _loading = true;
        var ti = CmbTheme.SelectedIndex;
        CmbTheme.Items.Clear();
        foreach (var k in new[] { "themeSystem", "themeLight", "themeDark" }) CmbTheme.Items.Add(Loc.T(k));
        CmbTheme.SelectedIndex = ti < 0 ? 0 : ti;
        _loading = false;
        BuildMoreMenu();
        if (_update != null) LblUpdate.Text = string.Format(Loc.T("updateAvailable"), _update.Version.ToString(3));
        UpdateCardLabel();
        RenderAll();
    }

    private void RenderAll() { RenderPersonal(); RenderSig(); RenderToken(); UpdateEnabled(); }

    // ---------- busy / errors ----------
    private void UpdateEnabled()
    {
        BtnRead.IsEnabled = BtnReadBig.IsEnabled = _cardPresent && !_busy;
        BtnReadToken.IsEnabled = _cardPresent && !_busy;
        BtnChangePin.IsEnabled = BtnUnblockPin.IsEnabled = BtnSignFile.IsEnabled = _cardPresent && !_busy;
        BtnVerify.IsEnabled = _cardPresent && !_busy && _vehicle == null && _health == null;
        if (_diagRun != null) _diagRun.IsEnabled = _cardPresent && !_busy;
        bool has = (_personal != null || _vehicle != null || _health != null) && !_busy;
        BtnPrint.IsEnabled = has; BtnPdf.IsEnabled = has; BtnMore.IsEnabled = has;
    }

    private async Task Run(Func<Task> work)
    {
        if (_busy) return;
        _busy = true; BusyBar.Visibility = Visibility.Visible; UpdateCardLabel();
        try { await work(); }
        catch (Exception ex) { ShowProblem(ex); }
        finally { _busy = false; BusyBar.Visibility = Visibility.Collapsed; UpdateCardLabel(); }
    }

    private void ShowProblem(Exception ex)
    {
        DiagLog.Error(ex);
        string t = "errGenericT", h = "errGenericH";
        if (ex is CardException ce)
        {
            if (ce.Code == Native.SCARD_E_NO_READERS_AVAILABLE) { t = "errNoReaderT"; h = "errNoReaderH"; }
            else if (ce.Code == Native.SCARD_E_NO_SMARTCARD || ce.Code == Native.SCARD_W_REMOVED_CARD || ce.Code == Native.SCARD_W_UNRESPONSIVE_CARD)
            { t = "errNoCardT"; h = "errNoCardH"; }
            else if (ce.Message.StartsWith("Unsupported card") || ce.Message.StartsWith("No token applet")) { t = "errUnsupportedT"; h = "errUnsupportedH"; }
        }
        ProblemBanner.Background = B("BadBgBrush"); LblProblemTitle.Foreground = B("BadBrush");
        LblProblemTitle.Text = Loc.T(t); LblProblemHint.Text = Loc.T(h);
        LblProblemHint.Visibility = Visibility.Visible;
        ShowBanner(error: true);
    }

    private bool _hasError;     // a red banner is showing: the mascot looks worried

    private void ShowBanner(bool error)
    {
        bool was = ProblemBanner.Visibility == Visibility.Visible;
        ProblemBanner.Visibility = Visibility.Visible;
        if (!was) Fx.FadeIn(ProblemBanner, -6, 200);
        _hasError = error;
        UpdateCardLabel();
    }

    private void ShowInfo(string text)
    {
        ProblemBanner.Background = B("BannerBrush"); LblProblemTitle.Foreground = B("TextBrush");
        LblProblemTitle.Text = text; LblProblemHint.Visibility = Visibility.Collapsed;
        ShowBanner(error: false);
    }

    private void HideProblem()
    {
        ProblemBanner.Visibility = Visibility.Collapsed;
        if (_hasError) { _hasError = false; UpdateCardLabel(); }
    }
    private void ProblemClose_Click(object s, RoutedEventArgs e) => HideProblem();

    // ---------- readers + automatic card detection ----------
    private readonly MascotArt _keyMascot = new() { Character = MascotCharacter.Key, Width = 170, Height = 170, HorizontalAlignment = HorizontalAlignment.Center };

    private ReaderMood Mood =>
        _busy ? ReaderMood.Busy : _readers.Count == 0 ? ReaderMood.NoReader : _hasError ? ReaderMood.Error
        : _cardPresent ? ReaderMood.Ready : ReaderMood.Waiting;

    /// One place for the reader / card status: the face and the line in the header, and the empty state of the first tab.
    private void UpdateCardLabel()
    {
        var mood = Mood;
        // one reader: its name as plain text; several: a list to choose from; none: nothing (the line above says it)
        LblReader.Text = _readers.Count == 1 ? _readers[0] : "";
        LblReader.Visibility = _readers.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        CmbReader.Visibility = _readers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        // the empty state tells what to do next (the status itself is in the header)
        EmptyMascot.Set(mood);
        _keyMascot.Set(mood);
        string title = mood switch
        {
            ReaderMood.Busy => "statusReading",
            ReaderMood.NoReader => "emptyNoReaderT",
            _ => _cardPresent ? "emptyReadyT" : "emptyNoCardT",
        };
        string hint = mood switch
        {
            ReaderMood.Busy => null,
            ReaderMood.NoReader => "emptyNoReaderH",
            _ => _cardPresent ? "emptyReadyH" : "emptyNoCardH",
        };
        LblEmptyTitle.Text = Loc.T(title);
        LblHint.Text = hint == null ? "" : Loc.T(hint);
        BtnReaderHelp.Visibility = mood == ReaderMood.NoReader ? Visibility.Visible : Visibility.Collapsed;      // which reader to get: the page opens in the browser
        bool canRead = _cardPresent && !_busy;
        if (canRead && BtnReadBig.Visibility != Visibility.Visible && EmptyState.Visibility == Visibility.Visible) Fx.Pop(BtnReadBig);
        BtnReadBig.Visibility = canRead ? Visibility.Visible : Visibility.Hidden;
        UpdateEnabled();
    }

    private void FillReaders(List<string> readers)
    {
        var prev = Reader;
        _loading = true;
        CmbReader.Items.Clear();
        foreach (var r in readers) CmbReader.Items.Add(r);
        if (readers.Count == 0) CmbReader.Items.Add(Loc.T("noReader"));
        CmbReader.SelectedItem = prev != null && readers.Contains(prev) ? prev : CmbReader.Items[0];
        _loading = false;
        _readers = readers;
    }

    private void Refresh()
    {
        try
        {
            FillReaders(_pc.ListReaders());
            _cardPresent = _readers.Count > 0 && _pc.Atr(Reader) != null;
            _lastTokenAtr = null;                  // another reader or card: the remembered ATR may not be this card's
            UpdateCardLabel();
            HideProblem();
            if (_cardPresent) _ = OfferBrowserAsync();
        }
        catch (Exception ex) { ShowProblem(ex); }
    }

    // ---- browser-login driver (Windows card minidriver, see DriverSetup.cs) ----

    private byte[] _lastTokenAtr;                  // ATR of the last card that has the CardEdge token applet
    private readonly HashSet<string> _driverAsked = new();

    /// A card with the CardEdge applet was inserted and the driver is not set up for it: ask once, then register it.
    private async Task OfferDriverAsync()
    {
        try
        {
            if (_demo || !DriverSetup.Available || !_cardPresent || _readers.Count == 0) return;
            var reader = Reader;
            var (atr, hasToken) = await Compat.Run(() => SerbianCard.ProbeToken(_pc, reader));
            if (!hasToken || atr == null) return;
            _lastTokenAtr = atr;
            var hex = DriverSetup.Hex(atr);
            if (DriverSetup.IsRegistered(atr) || DriverSetup.HandledByOtherDriver(atr) || _cfg.DriverDeclined.Contains(hex + ";") || !_driverAsked.Add(hex)) { UpdateDriverStatus(); return; }
            var answer = MessageBox.Show(this, Loc.T("driverAsk"), Loc.T("appTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) { _cfg.DriverDeclined += hex + ";"; _cfg.Save(); return; }
            await InstallDriverAsync(atr);
        }
        catch { /* the offer is optional: never disturb the reading */ }
    }

    private async Task InstallDriverAsync(byte[] atr)
    {
        var hex = DriverSetup.Hex(atr);
        bool ok = await Compat.Run(() => DriverSetup.RunElevated("--register-driver " + hex));
        if (ok) { _cfg.DriverDeclined = _cfg.DriverDeclined.Replace(hex + ";", ""); _cfg.Save(); }
        DiagLog.Add("Card driver install " + (ok ? "done" : "FAILED") + " (ATR " + hex + ")");
        ShowInfo(Loc.T(ok ? "driverDone" : "driverFail"));
        UpdateDriverStatus();
    }

    private void UpdateDriverStatus()
    {
        if (LblDriverStatus == null) return;
        bool avail = DriverSetup.Available, on = avail && DriverSetup.AnyRegistered();
        LblDriverStatus.Text = Loc.T(!avail ? "driverMissing" : on ? "driverOn" : "driverOff")
            + (_lastTokenAtr != null ? "\nATR: " + DriverSetup.Hex(_lastTokenAtr) : "");
        BtnDriverInstall.Visibility = avail ? Visibility.Visible : Visibility.Collapsed;
        BtnDriverRemove.Visibility = avail && on ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void DriverInstall_Click(object s, RoutedEventArgs e)
    {
        if (_lastTokenAtr == null)
        {
            if (_cardPresent) await Compat.Run(() => { var (a, t) = SerbianCard.ProbeToken(_pc, Reader); if (t) _lastTokenAtr = a; });
            if (_lastTokenAtr == null) { ShowInfo(Loc.T("driverNoCard")); return; }
        }
        await InstallDriverAsync(_lastTokenAtr);
    }

    private async void DriverRemove_Click(object s, RoutedEventArgs e)
    {
        bool ok = await Compat.Run(() => DriverSetup.RunElevated("--unregister-driver"));
        if (!ok) ShowInfo(Loc.T("driverFail"));
        UpdateDriverStatus();
    }

    /// What the browsers need, one question at a time: the card driver first, then Firefox (two dialogs must not appear together).
    private async Task OfferBrowserAsync()
    {
        await OfferDriverAsync();
        await OfferFirefoxAsync();
    }

    // ---- Firefox: it uses the Windows certificate store as well, but only while its preference for that is on (see FirefoxSetup.cs) ----

    private bool _firefoxAsked;

    /// The card is in the reader and a Firefox profile does not use the Windows certificates: ask once, then turn the preference on.
    private async Task OfferFirefoxAsync()
    {
        try
        {
            if (_demo || _firefoxAsked || _cfg.FirefoxDeclined || !_cardPresent) return;
            _firefoxAsked = true;                                    // before the first await: two overlapping calls must not both ask
            var st = await Compat.Run(() => FirefoxSetup.Check());
            if (st.Disabled.Count == 0) { _firefoxAsked = false; return; }          // nothing to ask: look again the next time
            if (MessageBox.Show(this, Loc.T("firefoxAsk"), Loc.T("appTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                _cfg.FirefoxDeclined = true; _cfg.Save(); UpdateFirefoxStatus();
                return;
            }
            EnableFirefox(st);
        }
        catch { /* the offer is optional: never disturb the reading */ }
    }

    private void EnableFirefox(FirefoxSetup.Status st)
    {
        int n = FirefoxSetup.Enable(st);
        if (n > 0) { _cfg.FirefoxDeclined = false; _cfg.Save(); }
        ShowInfo(Loc.T(n > 0 && n == st.Disabled.Count ? "firefoxDone" : "firefoxFail"));        // "done" only when every profile was changed
        UpdateFirefoxStatus();
    }

    private async void UpdateFirefoxStatus()
    {
        if (LblFirefoxStatus == null) return;
        FirefoxSetup.Status st;
        try { st = await Compat.Run(() => FirefoxSetup.Check()); }
        catch { return; }
        bool driverOn = DriverSetup.Available && DriverSetup.AnyRegistered();        // without our card driver the certificate is not in the store: do not claim Firefox is fine
        string text = st.Profiles == 0 ? null
            : st.Disabled.Count > 0 ? Loc.T("firefoxOff")
            : st.OldMajor > 0 ? string.Format(Loc.T("firefoxOld"), st.OldMajor)
            : driverOn ? Loc.T("firefoxOn") : null;
        LblFirefoxStatus.Text = text ?? "";
        LblFirefoxStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        BtnFirefoxFix.Visibility = st.Disabled.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FirefoxFix_Click(object s, RoutedEventArgs e) => EnableFirefox(FirefoxSetup.Check());

    // ---- the same actions as the Linux build: sign in to eUprava, set up and check the browser sign-in ----

    private const string EuLoginUrl = "https://euprava.gov.rs/prijava";
    private const string FeedbackUrl = "https://github.com/peregond/SuperCelik/issues/new";

    private void Feedback_Click(object s, RoutedEventArgs e) => OpenUrl(FeedbackUrl);

    private void CopyLogs_Click(object s, RoutedEventArgs e)
    {
        string state = "Readers: " + (_readers.Count == 0 ? "none" : string.Join(", ", _readers)) + "; card in the reader: " + (_cardPresent ? "yes" : "no")
            + "; card driver: " + (DriverSetup.Available ? (DriverSetup.AnyRegistered() ? "installed" : "not installed") : "not in this build")
            + (_lastTokenAtr != null ? "; ATR: " + DriverSetup.Hex(_lastTokenAtr) : "");
        try { Clipboard.SetText(DiagLog.Report(Updater.CurrentText, state)); ShowInfo(Loc.T("copyLogsDone")); }
        catch (Exception ex) { ShowProblem(ex); }
    }

    /// "Sign in to eUprava": offers the driver and the Firefox setting first (once, as when the card is inserted), then opens the page.
    private async void LoginEu_Click(object s, RoutedEventArgs e)
    {
        try { if (!_demo && _cardPresent) await OfferBrowserAsync(); }
        catch { }
        OpenUrl(EuLoginUrl);
    }

    /// The ATR of the card in the reader when it has the token applet (null: no card or another kind of card).
    private async Task<byte[]> TokenAtrAsync()
    {
        _lastTokenAtr = null;                      // always look at the card that is in the reader now
        if (!_cardPresent || _readers.Count == 0) return null;
        var reader = Reader;
        var (atr, hasToken) = await Compat.Run(() => SerbianCard.ProbeToken(_pc, reader));
        if (hasToken && atr != null) _lastTokenAtr = atr;
        return _lastTokenAtr;
    }

    /// "Set up browser sign-in": the card driver (Chrome, Edge) and the Firefox setting, whatever is missing.
    private async void SetupBrowser_Click(object s, RoutedEventArgs e)
    {
        if (_demo) { await RunBrowserCheck(); return; }
        try
        {
            if (DriverSetup.Available)
            {
                var atr = await TokenAtrAsync();
                if (atr == null) { await RunBrowserCheck(); return; }
                if (!DriverSetup.IsRegistered(atr) && !DriverSetup.HandledByOtherDriver(atr)) await InstallDriverAsync(atr);
            }
            var st = await Compat.Run(() => FirefoxSetup.Check());
            if (st.Disabled.Count > 0) EnableFirefox(st);
        }
        catch { ShowInfo(Loc.T("driverFail")); }
        await RunBrowserCheck();                   // the panel under the buttons is the answer: what is fine, what is not, what to do next
    }

    private void CheckClose_Click(object s, RoutedEventArgs e) => PnlCheck.Visibility = Visibility.Collapsed;

    private void AddCheckLine(bool ok, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        var g = Glyph(ok ? "\uE73E" : "\uE711", 13);
        g.Foreground = ok ? Brushes.SeaGreen : Brushes.Firebrick; g.Width = 22;
        row.Children.Add(g);
        row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Foreground = B("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
        LstCheck.Children.Add(row);
    }

    /// "Check browser sign-in": is a card in the reader, is the driver there, does Firefox use the Windows certificates; then what to do next.
    private async Task RunBrowserCheck()
    {
        LstCheck.Children.Clear();
        string step = null;
        try
        {
            if (_demo)
            {
                AddCheckLine(true, Loc.T("chkCardOk")); AddCheckLine(true, Loc.T("chkDriverOn")); AddCheckLine(true, Loc.T("chkFirefoxOn"));
                step = Loc.T("stepOk");
            }
            else if (_readers.Count == 0) { AddCheckLine(false, Loc.T("chkNoReader")); step = Loc.T("stepNoReader"); }
            else if (!_cardPresent) { AddCheckLine(false, Loc.T("chkNoCard")); step = Loc.T("stepNoCard"); }
            else
            {
                AddCheckLine(true, Loc.T("chkCardOk"));
                bool fine = true;
                if (!DriverSetup.Available) { AddCheckLine(false, Loc.T("chkDriverNone")); step = Loc.T("stepDriverNone"); fine = false; }
                else
                {
                    var atr = await TokenAtrAsync();
                    if (atr == null) { AddCheckLine(false, Loc.T("driverNoCard")); step = Loc.T("stepReinsert"); fine = false; }
                    else if (DriverSetup.IsRegistered(atr)) AddCheckLine(true, Loc.T("chkDriverOn"));
                    else if (DriverSetup.HandledByOtherDriver(atr)) AddCheckLine(true, Loc.T("chkDriverOther"));
                    else { AddCheckLine(false, Loc.T("chkDriverOff")); step = Loc.T("stepConnect"); fine = false; }
                }
                var st = await Compat.Run(() => FirefoxSetup.Check());
                if (st.Profiles > 0)
                {
                    if (st.Disabled.Count > 0) { AddCheckLine(false, Loc.T("chkFirefoxOff")); step ??= Loc.T("stepConnect"); fine = false; }
                    else if (st.OldMajor > 0) { AddCheckLine(false, string.Format(Loc.T("chkFirefoxOld"), st.OldMajor)); step ??= Loc.T("stepFirefoxOld"); fine = false; }
                    else AddCheckLine(true, Loc.T("chkFirefoxOn"));
                }
                if (fine) step = Loc.T("stepOk");
            }
        }
        catch { AddCheckLine(false, Loc.T("driverFail")); }
        LblCheckStep.Text = step ?? "";
        PnlCheck.Visibility = Visibility.Visible;
    }

    /// The three demo switches: one demo card at a time (the ID card, the health insurance card or the vehicle registration card).
    private void Demo_Click(object s, RoutedEventArgs e)
    {
        var box = (CheckBox)s;
        if (box.IsChecked == true)
        {
            if (_busy) { box.IsChecked = false; return; }              // a card operation is running: it would put real data over the demo data
            foreach (var other in new[] { ChkDemoCard, ChkDemoHealth, ChkDemoVehicle }) if (other != box) other.IsChecked = false;
            _demoKind = box == ChkDemoHealth ? "health" : box == ChkDemoVehicle ? "vehicle" : "card";
            LoadDemo(Tabs.SelectedIndex);
            box.IsChecked = true;
        }
        else
        {
            _demo = false; Fx.Enabled = true;
            _personal = null; _vehicle = null; _health = null; _token = null; _sig = null; _revealAll = false; _cardPresent = false; _readers = new(); _lastTokenAtr = null;
            FillReaders(_readers); ApplyLanguage();
            _poll.Start(); _idle.Start();
            Refresh();
        }
    }

    private void Refresh_Click(object s, RoutedEventArgs e) => Refresh();
    private void CmbReader_Changed(object s, SelectionChangedEventArgs e) { if (!_loading) Refresh(); }

    /// Silent background check: reader list and card insert / remove.
    private async void Poll()
    {
        if (_busy || _demo) return;
        try
        {
            var readers = _pc.ListReaders();
            if (!readers.SequenceEqual(_readers)) { FillReaders(readers); _lastTokenAtr = null; UpdateCardLabel(); }
            bool present = _readers.Count > 0 && _pc.Atr(Reader) != null;
            if (present == _cardPresent) return;
            _cardPresent = present; _lastTokenAtr = null;
            UpdateCardLabel();
            if (present)
            {
                HideProblem();
                _ = OfferBrowserAsync();
                if (_cfg.AutoRead) await Run(ReadCardAsync);
            }
            else if (_personal != null || _token != null || _vehicle != null || _health != null)
            {
                _personal = null; _vehicle = null; _health = null; _token = null; _sig = null; _revealAll = false; RenderAll();   // privacy: drop data when the card is removed
            }
        }
        catch { /* reader unplugged mid-poll: the next tick or a manual refresh reports it */ }
    }

    private void CheckIdle()
    {
        if (_demo || _cfg.AutoHideMinutes <= 0 || (_personal == null && _token == null && _vehicle == null && _health == null)) return;
        if ((DateTime.Now - _lastActivity).TotalMinutes < _cfg.AutoHideMinutes) return;
        _personal = null; _token = null; _sig = null; _vehicle = null; _health = null; _revealAll = false;
        RenderAll();
        ShowInfo(Loc.T("autoHidden"));
    }

    // ---------- personal ----------
    private async Task ReadCardAsync()
    {
        var reader = Reader;
        // one button for every card: an ID card, a foreigner card, a residence permit, a health insurance card or a vehicle registration card
        if (await Compat.Run(() => SerbianCard.HasEidApplet(_pc, reader)))
        {
            var p = await Compat.Run(() => SerbianCard.ReadPersonalData(_pc, reader));
            _personal = p; _vehicle = null; _health = null; _sig = null; _revealAll = false; HideProblem();
        }
        else if (await Compat.Run(() => HealthCard.IsHealthCard(_pc, reader)))
        {
            var h = await Compat.Run(() => HealthCard.Read(_pc, reader));
            _health = h; _personal = null; _vehicle = null; _sig = null; _revealAll = false; HideProblem();
        }
        else
        {
            var v = await Compat.Run(() => VehicleCard.Read(_pc, reader));
            _vehicle = v; _personal = null; _health = null; _sig = null; _revealAll = false; HideProblem();
        }
        RenderAll();
    }

    private async void Read_Click(object s, RoutedEventArgs e) => await Run(ReadCardAsync);

    internal static List<(string Key, string Value)> Rows(PersonalData p, bool includeJmbg = true)
    {
        var f = p.Fixed; var d = p.Document;
        var rows = new List<(string, string)> { ("surname", f.Surname), ("givenName", f.GivenName) };
        if (p.CardType == CardType.ID2014 && f.ParentGivenName.Length > 0) rows.Add(("parentName", f.ParentGivenName));
        rows.Add(("dob", f.DateOfBirth)); rows.Add(("sex", f.Sex));
        rows.Add(("placeOfBirth", string.Join(", ", new[] { f.PlaceOfBirth, f.CommunityOfBirth, f.StateOfBirth }.Where(x => x.Length > 0))));
        if (f.NationalityFull.Length > 0) rows.Add(("nationality", f.NationalityFull));
        if (includeJmbg) rows.Add(("jmbg", f.PersonalNumber));
        rows.Add(("address", p.Variable.Formatted));
        rows.Add(("docNumber", d.DocRegNo));
        if (d.DocumentSerialNumber.Length > 0) rows.Add(("docSerial", d.DocumentSerialNumber));
        rows.Add(("issuedBy", d.IssuingAuthority)); rows.Add(("issueDate", d.IssuingDate)); rows.Add(("expiryDate", d.ExpiryDate));
        return rows;
    }

    internal static string DocTypeName(CardType t) =>
        Loc.T(t switch { CardType.IF2020 => "docIF", CardType.RP2024 => "docRP", _ => "docID" });

    private static bool TryDate(string s, out DateTime d) =>
        DateTime.TryParseExact(s, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

    private void SetExpiry(Border pill, TextBlock label, DateTime until)
    {
        int days = (until.Date - DateTime.Today).Days;
        if (days < 0) SetPill(pill, label, "✘  " + Loc.T("expiredOn"), "BadBrush", "BadBgBrush");
        else if (days <= 90) SetPill(pill, label, "⚠  " + string.Format(Loc.T("expiresIn"), days), "WarnBrush", "WarnBgBrush");
        else SetPill(pill, label, "✔  " + string.Format(Loc.T("expiresIn"), days), "OkBrush", "OkBgBrush");
    }

    private void UpdateEye()
    {
        BtnEye.Visibility = (_personal != null || _vehicle != null || _health != null) && _cfg.MaskSensitive ? Visibility.Visible : Visibility.Collapsed;
        // eye = data is hidden (click to show); crossed eye = data is shown (click to hide)
        SetBtn(BtnEye, _revealAll ? "\uED1A" : "\uE7B3", _revealAll ? Loc.T("hideValue") : Loc.T("reveal"));
    }

    private void Eye_Click(object s, RoutedEventArgs e) { _revealAll = !_revealAll; RenderPersonal(); }

    private void RenderPersonal()
    {
        UpdateEye();
        FieldsPanel.Children.Clear();
        ImgPortrait.Source = null;
        bool has = _personal != null || _vehicle != null || _health != null;
        bool appeared = has && PersonalContent.Visibility != Visibility.Visible;
        bool emptied = !has && EmptyState.Visibility != Visibility.Visible;
        PersonalContent.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        if (appeared) Fx.FadeIn(PersonalContent);
        if (emptied) Fx.FadeIn(EmptyState, 0);
        if (!has) return;

        bool veh = _vehicle != null, hlt = _health != null;
        ((UIElement)ImgPortrait.Parent).Visibility = veh || hlt ? Visibility.Collapsed : Visibility.Visible;   // a vehicle and a health card have no photo
        LblName.Text = veh ? _vehicle.RegistrationNumber : hlt ? _health.FullName : $"{_personal.Fixed.GivenName} {_personal.Fixed.Surname}".Trim();
        LblDocType.Text = veh ? Loc.T("vehTitle") : hlt ? Loc.T("hTitle") : DocTypeName(_personal.CardType);
        ImgPortrait.Source = veh || hlt ? null : LoadImage(_personal.Portrait);
        string expiry = veh ? _vehicle.ExpiryDate : hlt ? (_health.Permanent ? "" : _health.ExpiryDate) : _personal.Document.ExpiryDate;
        if (TryDate(expiry, out var until)) SetExpiry(PillExpiry, LblExpiry, until);
        else PillExpiry.Visibility = Visibility.Collapsed;

        var entries = veh ? VehicleRows.Entries(_vehicle) : hlt ? HealthRows.Entries(_health)
                    : Rows(_personal).ConvertAll(x => ((string)null, x.Item1, x.Item2));
        foreach (var (heading, key, value) in entries)
        {
            if (heading != null)
            {
                // a group title takes a line of its own, like the section headings of MUP's printout
                FieldsPanel.Children.Add(new TextBlock { Text = Loc.T(heading), Width = 4000, FontSize = 13, FontWeight = FontWeights.SemiBold,
                    Foreground = B("TextBrush"), Margin = new Thickness(0, 4, 0, 10) });
                continue;
            }
            bool sensitive = Sensitive.Contains(key) || Array.IndexOf(VehicleRows.Sensitive, key) >= 0 || Array.IndexOf(HealthRows.Sensitive, key) >= 0;
            bool hidden = sensitive && _cfg.MaskSensitive && !_revealAll;

            var cell = new DockPanel { Width = 290, Margin = new Thickness(0, 0, 14, 14) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            DockPanel.SetDock(buttons, Dock.Right);

            var copy = IconBtn("", Loc.T("copy"));
            var v = value;
            copy.Click += (_, _) => { try { Clipboard.SetText(v); } catch { } Flash(copy); };
            // quiet until needed: the copy button shows when the pointer is over the field (or it has keyboard focus)
            copy.Opacity = 0;
            cell.Background = Brushes.Transparent;      // so that the whole cell reacts to the pointer
            cell.MouseEnter += (_, _) => Fx.To(copy, OpacityProperty, 1, 120);
            cell.MouseLeave += (_, _) => { if (!copy.IsKeyboardFocused) Fx.To(copy, OpacityProperty, 0, 160); };
            copy.GotKeyboardFocus += (_, _) => Fx.To(copy, OpacityProperty, 1, 0);
            copy.LostKeyboardFocus += (_, _) => { if (!cell.IsMouseOver) Fx.To(copy, OpacityProperty, 0, 160); };
            buttons.Children.Add(copy);
            cell.Children.Add(buttons);

            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = Loc.T(key), FontSize = 11, Foreground = B("MutedBrush"), Margin = new Thickness(0, 0, 0, 2) });
            text.Children.Add(new TextBox
            {
                Text = hidden ? "••••••••••" : value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("TextBrush"), TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0),
            });
            cell.Children.Add(text);
            FieldsPanel.Children.Add(cell);
        }
    }

    internal static BitmapImage LoadImage(byte[] jpeg)
    {
        if (jpeg == null || jpeg.Length == 0) return null;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = new MemoryStream(jpeg);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    // ---------- "More" menu: copy all / save photo / JSON ----------
    private void BuildMoreMenu()
    {
        MoreMenu.Items.Clear();
        MenuItem Item(string glyph, string text, RoutedEventHandler h)
        {
            var mi = new MenuItem { Header = text, Icon = Glyph(glyph, 14) };
            mi.Click += h; return mi;
        }
        MoreMenu.Items.Add(Item("", Loc.T("copyAll"), (_, _) => CopyAll()));
        MoreMenu.Items.Add(Item("", Loc.T("savePhoto"), (_, _) => SavePhoto()));
        MoreMenu.Items.Add(Item("", Loc.T("exportJson"), (_, _) => ExportJson()));
    }

    private void More_Click(object s, RoutedEventArgs e)
    {
        MoreMenu.PlacementTarget = BtnMore; MoreMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; MoreMenu.IsOpen = true;
    }

    private void CopyAll()
    {
        if (_personal == null && _health == null) return;
        var sb = new StringBuilder();
        foreach (var (k, v) in _health != null ? HealthRows.Build(_health) : Rows(_personal)) sb.AppendLine($"{Loc.T(k)}: {v}");
        try { Clipboard.SetText(sb.ToString()); ShowInfo(Loc.T("copied")); } catch (Exception ex) { ShowProblem(ex); }
    }

    private void SavePhoto()
    {
        if (_personal?.Portrait == null) return;
        var dlg = new SaveFileDialog { Filter = "JPEG (*.jpg)|*.jpg", FileName = "photo.jpg", DefaultExt = ".jpg" };
        if (dlg.ShowDialog(this) == true) File.WriteAllBytes(dlg.FileName, _personal.Portrait);
    }

    private void ExportJson()
    {
        if (_personal == null && _health == null) return;
        var dlg = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "SuperCelik.json", DefaultExt = ".json" };
        if (dlg.ShowDialog(this) != true) return;
        var obj = new Dictionary<string, string> { ["cardType"] = _health != null ? "Health" : _personal.CardType.ToString() };
        foreach (var (k, v) in _health != null ? HealthRows.Build(_health) : Rows(_personal)) obj[k] = v;
        File.WriteAllText(dlg.FileName, Compat.ToJsonReadable(obj));
    }

    // ---------- signature ----------
    private async void Verify_Click(object s, RoutedEventArgs e) => await Run(async () =>
    {
        var reader = Reader;
        var (a, b) = await Compat.Run(() => (SerbianCard.Verify(_pc, reader, SerbianCard.Block.Fixed), SerbianCard.Verify(_pc, reader, SerbianCard.Block.Variable)));
        _sig = a.Result == SigResult.Invalid ? a : b.Result == SigResult.Invalid ? b
             : a.Result == SigResult.ChainNotTrusted ? a : b;
        HideProblem(); RenderSig();
    });

    private void RenderSig()
    {
        if (_sig == null) { PillSig.Visibility = Visibility.Collapsed; return; }
        bool wasShown = PillSig.Visibility == Visibility.Visible;
        try { RenderSigPill(); } finally { if (!wasShown) Fx.Pop(PillSig); }
    }

    private void RenderSigPill()
    {
        switch (_sig.Result)
        {
            case SigResult.Ok: SetPill(PillSig, LblSig, "✔  " + Loc.T("sigOk"), "OkBrush", "OkBgBrush"); break;
            case SigResult.ChainNotTrusted: SetPill(PillSig, LblSig, "⚠  " + Loc.T("sigChain"), "WarnBrush", "WarnBgBrush"); break;
            default: SetPill(PillSig, LblSig, "✘  " + Loc.T("sigBad"), "BadBrush", "BadBgBrush"); break;
        }
    }

    // ---------- token ----------
    private async void ReadToken_Click(object s, RoutedEventArgs e) => await Run(async () =>
    {
        var reader = Reader;
        _token = await Compat.Run(() => SerbianCard.ReadToken(_pc, reader));
        HideProblem(); RenderToken();
    });

    // ---------- PIN / PUK / signing (each wrong PIN/PUK burns a card try: one attempt, no retries) ----------
    private static bool ValidPin(string p) => p != null && p.Length is >= 4 and <= 8 && p.All(c => c is >= '0' and <= '9');

    private async Task PinOp(Func<Task> work)
    {
        await Run(async () =>
        {
            try { await work(); }
            catch (PinException pe)
            {
                ShowInfo(pe.Blocked ? Loc.T("pinBlockedMsg") : string.Format(Loc.T("pinWrong"), pe.TriesLeft));
            }
            catch (ArgumentException) { ShowInfo(Loc.T("pinInvalid")); }
        });
    }

    /// Three separate dialogs (current/PUK, new, confirm) so it is always clear which PIN is being asked for.
    private string[] AskPinSteps(string title, string firstNoteKey, string firstLabelKey)
    {
        var a = PinDialog.Ask(this, title, Loc.T(firstNoteKey) + "\n\n" + Loc.T("pinWarn"), Loc.T(firstLabelKey));
        if (a == null) return null;
        var b = PinDialog.Ask(this, title, Loc.T("pinStepNew"), Loc.T("pinNew"));
        if (b == null) return null;
        var c = PinDialog.Ask(this, title, Loc.T("pinStepConfirm"), Loc.T("pinNew2"));
        if (c == null) return null;
        return new[] { a[0], b[0], c[0] };
    }

    private async void ChangePin_Click(object s, RoutedEventArgs e)
    {
        var v = AskPinSteps(Loc.T("changePin"), "pinStepOld", "pinOld");
        if (v == null) return;
        if (!v.All(ValidPin)) { ShowInfo(Loc.T("pinInvalid")); return; }
        if (v[1] != v[2]) { ShowInfo(Loc.T("pinMismatch")); return; }
        var reader = Reader;
        await PinOp(async () =>
        {
            await Compat.Run(() => SerbianCard.ChangeTokenPin(_pc, reader, v[0], v[1]));
            ShowInfo(Loc.T("pinChanged"));
        });
    }

    private async void UnblockPin_Click(object s, RoutedEventArgs e)
    {
        var v = AskPinSteps(Loc.T("unblockPin"), "pinStepPuk", "pukEnter");
        if (v == null) return;
        if (!v.All(ValidPin)) { ShowInfo(Loc.T("pinInvalid")); return; }
        if (v[1] != v[2]) { ShowInfo(Loc.T("pinMismatch")); return; }
        var reader = Reader;
        await PinOp(async () =>
        {
            await Compat.Run(() => SerbianCard.UnblockTokenPin(_pc, reader, v[0], v[1]));
            ShowInfo(Loc.T("pinUnblocked"));
        });
    }

    private async void SignFile_Click(object s, RoutedEventArgs e)
    {
        var open = new OpenFileDialog();
        if (open.ShowDialog(this) != true) return;
        // read the certificates first (no PIN): the user picks one if there are several, and hears before typing
        // the PIN when it is not a signing certificate
        var certs = new List<TokenCertificate>();
        var probeReader = Reader;
        await Run(async () =>
        {
            try { certs = (await Compat.Run(() => SerbianCard.ReadToken(_pc, probeReader))).Certificates; }
            catch (Exception ex) { DiagLog.Error(ex); }     // signing reads the card again and reports its own errors
        });
        TokenCertificate chosen = certs.FirstOrDefault();
        if (certs.Count > 1)
        {
            var items = certs.Select((c, i) => $"{i + 1}. " + Loc.T(Crypto.LacksNonRepudiation(c.Der) ? "certOther" : "certSigning")).ToArray();
            int pick = PinDialog.Choose(this, Loc.T("certChoose"), items);
            if (pick < 0) return;
            chosen = certs[pick];
        }
        var note = Loc.T("pinWarn");
        if (chosen != null && Crypto.LacksNonRepudiation(chosen.Der))
            note = Loc.T(certs.Any(c => !Crypto.LacksNonRepudiation(c.Der)) ? "signOtherCert" : "signNotQualified") + "\n\n" + note;
        var v = PinDialog.Ask(this, Loc.T("signFile"), note, Loc.T("pinEnter"));
        if (v == null) return;
        if (!ValidPin(v[0])) { ShowInfo(Loc.T("pinInvalid")); return; }
        var save = new SaveFileDialog { Filter = "CMS signature (*.p7s)|*.p7s", FileName = Path.GetFileName(open.FileName) + ".p7s", DefaultExt = ".p7s" };
        if (save.ShowDialog(this) != true) return;
        var reader = Reader; var pin = v[0]; var src = open.FileName; var dst = save.FileName;
        await PinOp(async () =>
        {
            var p7s = await Compat.Run(() =>
            {
                // the very certificate the user saw: with another card inserted meanwhile, nothing is signed
                var tok = SerbianCard.ReadToken(_pc, reader);
                var cert = tok.Certificates.FirstOrDefault(c => chosen == null || c.Der.SequenceEqual(chosen.Der));
                if (cert == null) throw new CardException(Loc.T("signNeedCert"));
                var data = File.ReadAllBytes(src);
                return Crypto.SignDetachedCms(data, cert.Der,
                    di => SerbianCard.TokenSign(_pc, reader, pin, cert.KeyFile, di));
            });
            File.WriteAllBytes(dst, p7s);
            ShowInfo(string.Format(Loc.T("signed"), Path.GetFileName(dst)));
        });
    }

    private void RenderToken()
    {
        LstCerts.Children.Clear();
        LblTokenInfo.Text = _token == null ? "" : $"{_token.Label}  {_token.Serial}".Trim();
        if (_token == null)
        {
            _keyMascot.Set(Mood);
            Fx.FadeIn(_keyMascot);
            LstCerts.Children.Add(_keyMascot);
            LstCerts.Children.Add(new TextBlock { Text = Loc.T("hintToken"), Foreground = B("MutedBrush"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
            return;
        }
        foreach (var c in _token.Certificates)
        {
            var box = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            var top = new DockPanel();
            var pill = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
            var pt = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
            pill.Child = pt;
            SetPill(pill, pt, c.ChainTrusted ? "✔  " + Loc.T("chainOk") : "⚠  " + Loc.T("sigChain"),
                    c.ChainTrusted ? "OkBrush" : "WarnBrush", c.ChainTrusted ? "OkBgBrush" : "WarnBgBrush");
            DockPanel.SetDock(pill, Dock.Right);
            top.Children.Add(pill);
            top.Children.Add(new TextBlock { Text = c.Label.Length > 0 ? c.Label : c.Subject, Foreground = B("TextBrush"), FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            box.Children.Add(top);

            if (c.Issuer.Length > 0)
                box.Children.Add(new TextBlock { Text = $"{Loc.T("certIssuer")}: {c.Issuer}", Foreground = B("MutedBrush"), Margin = new Thickness(0, 4, 0, 0) });
            if (c.NotAfter != default)
            {
                var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                row.Children.Add(new TextBlock
                {
                    Text = string.Format(Loc.T("certValid"), c.NotBefore.ToString("dd.MM.yyyy"), c.NotAfter.ToString("dd.MM.yyyy")),
                    Foreground = B("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
                });
                var ep = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3) };
                var et = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold }; ep.Child = et;
                SetExpiry(ep, et, c.NotAfter);
                row.Children.Add(ep);
                box.Children.Add(row);
            }
            var export = new Button { Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            SetBtn(export, "", Loc.T("exportCert"));
            var cert = c;
            export.Click += (_, _) =>
            {
                var dlg = new SaveFileDialog { Filter = "Certificate (*.cer)|*.cer", FileName = "certificate.cer", DefaultExt = ".cer" };
                if (dlg.ShowDialog(this) == true) File.WriteAllBytes(dlg.FileName, cert.Der);
            };
            box.Children.Add(export);
            LstCerts.Children.Add(new Border { BorderBrush = B("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 4), Child = box });
        }
    }

    // ---------- print (with preview) / PDF ----------
    private void Print_Click(object s, RoutedEventArgs e)
    {
        if (_vehicle != null) { var vv = _vehicle; new PreviewWindow((w, h) => VehicleSheet.Build(vv, w, h, _cfg.PrintJmbg)) { Owner = this }.ShowDialog(); return; }
        if (_health != null) { var hh = _health; new PreviewWindow((w, h) => VehicleSheet.Build(hh, w, h, _cfg.PrintJmbg)) { Owner = this }.ShowDialog(); return; }
        if (_personal == null) return;
        var pp = _personal;
        new PreviewWindow((w, h) => PrintSheet.Build(pp, w, h, _cfg.PrintJmbg)) { Owner = this }.ShowDialog();
    }

    private void Pdf_Click(object s, RoutedEventArgs e)
    {
        if (_personal == null && _vehicle == null && _health == null) return;
        var dlg = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", FileName = "SuperCelik.pdf", DefaultExt = ".pdf" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            PdfWriter.SaveSheet(_vehicle != null ? VehicleSheet.Build(_vehicle, 793.7, 1122.5, _cfg.PrintJmbg)
                                : _health != null ? VehicleSheet.Build(_health, 793.7, 1122.5, _cfg.PrintJmbg)
                                                 : PrintSheet.Build(_personal, 793.7, 1122.5, _cfg.PrintJmbg), dlg.FileName);   // A4 @ 96 dpi
            ShowInfo($"{Loc.T("pdfSaved")}: {dlg.FileName}");
        }
        catch (Exception ex) { ShowProblem(ex); }
        finally { Mouse.OverrideCursor = null; }
    }

    // ---------- settings ----------
    private void Theme_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || CmbTheme.SelectedIndex < 0) return;
        _cfg.Theme = CmbTheme.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
        Theme.Apply(_cfg.Theme); _cfg.Save();
        UpdateCardLabel(); RenderAll();
    }

    private void Setting_Click(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.MaskSensitive = ChkMask.IsChecked == true;
        _cfg.PrintJmbg = ChkPrintJmbg.IsChecked == true;
        _cfg.AutoRead = ChkAutoRead.IsChecked == true;
        _cfg.AutoUpdate = ChkAutoUpdate.IsChecked == true;
        _cfg.AutoHideMinutes = int.TryParse(TxtAutoHide.Text, out var m) ? Compat.Clamp(m, 0, 240) : 3;
        TxtAutoHide.Text = _cfg.AutoHideMinutes.ToString();
        _cfg.Save();
        RenderPersonal();
    }

    // ---------- updates ----------
    private async Task AutoCheckUpdateAsync()
    {
        try
        {
            var (info, _) = await Updater.CheckAsync();
            if (info == null) return;
            _update = info;
            LblUpdate.Text = string.Format(Loc.T("updateAvailable"), info.Version.ToString(3));
            UpdateBanner.Visibility = Visibility.Visible;
        }
        catch { /* offline: stay silent */ }
    }

    // the site pages open in the language of the app (?lang=), the changelog in this app's own section (?app=)
    private static string LangCode => Loc.SiteCode;
    private static string ReaderPageUrl => "https://celik.peregon.cc/reader/?lang=" + LangCode;
    private static string ChangelogUrl => "https://celik.peregon.cc/changelog/?lang=" + LangCode + "&app=windows";

    private static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void ReaderHelp_Click(object s, RoutedEventArgs e) => OpenUrl(ReaderPageUrl);
    private void WhatsNew_Click(object s, RoutedEventArgs e) => OpenUrl(ChangelogUrl);

    private async void CheckUpdates_Click(object s, RoutedEventArgs e)
    {
        LblUpdateStatus.Text = "…";
        try
        {
            var (info, reachable) = await Updater.CheckAsync();
            if (!reachable) { LblUpdateStatus.Text = Loc.T("updateUnavailable"); return; }
            if (info == null) { LblUpdateStatus.Text = Loc.T("upToDate"); return; }
            _update = info;
            LblUpdate.Text = string.Format(Loc.T("updateAvailable"), info.Version.ToString(3));
            UpdateBanner.Visibility = Visibility.Visible;
            LblUpdateStatus.Text = LblUpdate.Text;
        }
        catch { LblUpdateStatus.Text = Loc.T("updateUnavailable"); }
    }

    private async void Update_Click(object s, RoutedEventArgs e)
    {
        if (_update == null) return;
        BtnUpdate.IsEnabled = false;
        LblUpdate.Text = Loc.T("updateDownloading");
        try
        {
            var path = await Updater.DownloadAsync(_update);
            Updater.RunInstaller(path, _update.Sha256);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            BtnUpdate.IsEnabled = true;
            LblUpdate.Text = string.Format(Loc.T("updateAvailable"), _update.Version.ToString(3));
            ShowProblem(new Exception($"{Loc.T("updateFailed")}: {ex.Message}"));
        }
    }

    // ---------- demo / screenshot (fictional data) ----------
    /// `state` (screenshots of the empty states): noreader | nocard | ready | busy | error
    internal void LoadDemo(int tab, bool dark = false, bool problem = false, string state = null)
    {
        _demo = true; _poll.Stop(); _idle.Stop();
        Fx.Enabled = false;      // a screenshot must not catch a half-finished fade
        if (dark) { _cfg.Theme = "dark"; Theme.Apply("dark"); }
        _cardPresent = true;
        _readers = new() { "Demo Reader" }; FillReaders(_readers);
        _personal = new PersonalData
        {
            CardType = CardType.RP2024,
            Document = new DocumentData { DocRegNo = "001234567", DocumentSerialNumber = "RS1234567", IssuingAuthority = "MUP RS", IssuingDate = "01.01.2024", ExpiryDate = DateTime.Today.AddDays(412).ToString("dd.MM.yyyy") },
            Fixed = new FixedPersonalData { Surname = "PETROVIĆ", GivenName = "MARKO", Sex = "M", DateOfBirth = "01.01.1990", StateOfBirth = "Srbija", PersonalNumber = "0101990710000", NationalityFull = "Srbija" },
            Variable = new VariablePersonalData { Place = "Beograd", Community = "Stari Grad", Street = "Knez Mihailova", HouseNumber = "1" },
        };
        _sig = new SigStatus { Result = SigResult.Ok };
        // the demo card: the ID card, or (Settings switches, or `--vehicle` / `--health` for screenshots) a vehicle registration or health insurance card
        var kind = _demoKind;
        if (Environment.GetCommandLineArgs().Contains("--vehicle")) kind = "vehicle";
        if (Environment.GetCommandLineArgs().Contains("--health")) kind = "health";
        _vehicle = null; _health = null;      // switching from one demo card to another
        if (kind == "vehicle") { _vehicle = VehicleRows.Demo(); _personal = null; _sig = null; }
        if (kind == "health") { _health = HealthRows.Demo(); _personal = null; _sig = null; }
        _token = new TokenInfo { Label = "NetSeT's CardEdge Token", Serial = "RP000000000" };
        _token.Certificates.Add(new TokenCertificate
        {
            Label = "MARKO PETROVIC 000000000 Auth", ChainTrusted = true, Issuer = "MUP Stranci CA 4",
            NotBefore = DateTime.Today.AddMonths(-14), NotAfter = DateTime.Today.AddDays(75), Der = new byte[] { 0 },
        });
        if (state != null)
        {
            _personal = null; _sig = null; _token = null; _vehicle = null; _health = null;
            if (state == "noreader") { _readers = new(); FillReaders(_readers); _cardPresent = false; }
            if (state == "nocard") _cardPresent = false;
            if (state == "busy") _busy = true;
        }
        Tabs.SelectedIndex = tab;
        HideProblem();
        ApplyLanguage();
        if (problem) ShowProblem(new CardException(Native.SCARD_E_NO_READERS_AVAILABLE, "ListReaders"));
        if (state == "error") ShowProblem(new CardException("Unsupported card (demo)"));
    }

    /// The printout as a PNG (testing the page fit): `longData` makes the rows wrap, like a real permit with long entries.
    internal void ExportDemoSheetPng(string path, bool longData)
    {
        _personal.CardType = CardType.RP2024;
        if (longData)
        {
            _personal.Fixed.ENote = "Strani državljanin sa dugotrajnim boravkom, napomena u čipu koja se proteže kroz dva reda teksta na obrascu";
            _personal.Fixed.PlaceOfBirth = "Novi Sad, Autonomna Pokrajina Vojvodina, Republika Srbija, Evropa";
            _personal.Variable.Street = "Bulevar despota Stefana Lazarevića i Knjaza Miloša Obrenovića";
            _personal.Variable.HouseNumber = "128";
        }
        var el = PrintSheet.Build(_personal, 793.7, 1122.5, true);
        var rtb = new RenderTargetBitmap(794, 1123, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }

    internal void ExportDemoPdf(string path) => PdfWriter.SaveSheet(_vehicle != null ? VehicleSheet.Build(_vehicle, 793.7, 1122.5, true)
                                                                    : _health != null ? VehicleSheet.Build(_health, 793.7, 1122.5, true)
                                                                    : PrintSheet.Build(_personal, 793.7, 1122.5, true), path);

    internal void SaveScreenshot(string path)
    {
        UpdateLayout();
        var el = (FrameworkElement)Content;
        var rtb = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
        // the window background is not part of Content: paint it first, or the dark theme comes out on white
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight));
        rtb.Render(bg);
        rtb.Render(el);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }
}

/// The printout of the official MUP Čelik application ("ČITAČ ELEKTRONSKE LIČNE KARTE: ŠTAMPA PODATAKA"),
/// reproduced one-to-one: same A4 page, positions (in points), line widths, font sizes, labels and footnotes.
/// It is a standard document — do not restyle it. Same layout as MupPrintView on macOS.
internal static class PrintSheet
{
    private const double PageW = 595.28, PageH = 841.89;
    private const double LeftMargin = 58.8, RightMargin = 535, TextLeftMargin = 67.3;

    public static FrameworkElement Build(PersonalData p, double w, double h, bool includeJmbg)
    {
        var page = new Sheet(p, includeJmbg).Draw();
        var root = new Viewbox { Width = w, Height = h, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top, Child = page };
        var host = new Grid { Width = w, Height = h, Background = Brushes.White };
        host.Children.Add(root);
        host.Measure(new Size(w, h));
        host.Arrange(new Rect(0, 0, w, h));
        host.UpdateLayout();
        return host;
    }

    private sealed class Sheet
    {
        private readonly PersonalData _p;
        private readonly bool _jmbg;
        private readonly Canvas _c = new() { Width = PageW, Height = PageH, Background = Brushes.White };
        private readonly Typeface _face = new(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private readonly Canvas _content = new() { Width = PageW, Height = PageH };   // the form itself; may be scaled to fit
        private double _y, _lineWidth = 1, _fontSize = 13.5, _rowStep = 24.67;
        private int _rowCount;
        private const double BottomLimit = 826;

        public Sheet(PersonalData p, bool includeJmbg) { _p = p; _jmbg = includeJmbg; _c.Children.Add(_content); }

        /// The form is laid out top to bottom, so long data (wrapped addresses, a note) pushes the footnotes off the page.
        /// If it does not fit, the rows are packed a little tighter and, as a last resort, the page is scaled down a few percent.
        public Canvas Draw()
        {
            _rowStep = 24.67;
            double natural = Layout();
            double scale = 1;
            if (natural > BottomLimit)
            {
                _rowStep = Math.Max(18, _rowStep - (natural - BottomLimit) / Math.Max(_rowCount, 1));
                double packed = Layout();
                if (packed > BottomLimit) scale = BottomLimit / packed;
            }
            _content.RenderTransform = new ScaleTransform(scale, scale);
            return _c;
        }

        /// Draws the whole page afresh and returns the y where it ends.
        private double Layout()
        {
            _content.Children.Clear();
            _y = 0; _lineWidth = 1; _fontSize = 13.5; _rowCount = 0;
            if (_p.CardType == CardType.IF2020) Foreigner(false);
            else if (_p.CardType == CardType.RP2024) Foreigner(true);
            else Regular();
            return _y;
        }

        private void Regular()
        {
            Header(68.5, 88);
            Photo(102.8);
            _y = 276;
            Line(1.08);
            Section("Podaci o građaninu", true);
            var f = _p.Fixed; var v = _p.Variable;
            Row("Prezime:", f.Surname);
            Row("Ime:", f.GivenName);
            Row("Ime jednog roditelja:", f.ParentGivenName);
            Row("Datum rođenja:", Date(f.DateOfBirth));
            Row("Mesto rođenja\nopština i država:", Join(f.PlaceOfBirth, f.CommunityOfBirth, f.StateOfBirth));
            Row(AddressLabel, Address);
            Row("Datum promene adrese:", Date(v.AddressDate));
            if (_jmbg) Row("JMBG:", f.PersonalNumber);
            Row("Pol:", f.Sex);
            DocumentSection(false);
            PrintDate();
            if (_y < 700) _y = 730.6;
            Line(0.83);
            _fontSize = 9;
            _y += 10;
            Notes(
                "1. U čipu lične karte, podaci o imenu i prezimenu imaoca lične karte ispisani su na nacionalnom pismu onako kako su",
                "ispisani na samom obrascu lične karte, dok su ostali podaci ispisani latiničkim pismom.",
                "2. Ako se ime lica sastoji od dve reči čija je ukupna dužina između 20 i 30 karaktera ili prezimena od dve reči čija je",
                "ukupna dužina između 30 i 36 karaktera, u čipu lične karte izdate pre 18.08.2014. godine, druga reč u imenu ili prezimenu",
                "skraćuje se na prva dva karaktera");
            _y += 15.7;
            Line(null);
        }

        private void Foreigner(bool permit)
        {
            Header(64.95, 79.8);
            Photo(86);
            _y = 250;
            Line(1.08);
            Section("Podaci o strancu", true);
            var f = _p.Fixed; var v = _p.Variable;
            Row("Prezime:", f.Surname);
            Row("Ime:", f.GivenName);
            Row("Državljanstvo:", f.NationalityFull);
            Row("Datum rođenja:", Date(f.DateOfBirth));
            if (permit)
            {
                Row("Mesto rođenja,\nopština i država:", Join(f.PlaceOfBirth, f.CommunityOfBirth, f.StateOfBirth));
                Row(AddressLabel, Address);
            }
            else
            {
                Row("Osnov boravka:", f.PurposeOfStay);
                Row(AddressLabel, Join(v.State, Address));
            }
            Row("Datum promene adrese:", Date(v.AddressDate));
            if (_jmbg) Row("Evidencijski broj\nstranca:", f.PersonalNumber);
            Row("Pol:", f.Sex);
            if (permit)
            {
                Row("Osnov boravka:", f.PurposeOfStay);
                Row("Napomena:", f.ENote);
            }
            DocumentSection(permit);
            PrintDate();
            Line(0.83);
            _fontSize = 9;
            _y += 4;
            if (permit) Notes(
                "1. U čipu dozvole za privremeni boravak i rad, podaci o imenu i prezimenu imaoca dozvole ispisani su onako kako su",
                "ispisani na samom obrascu dozvole za privremeni boravak latiničnim pismom.",
                "2. Ako se ime ili prezime stranca sastoji od dve ili više reči čija dužina prelazi 30 karaktera za ime, odnosno 36 karaktera",
                "za prezime u čip se upisuje puno ime stranca, a na obrascu dozvole za privremeni boravak se upisuje do 30 karaktera za",
                "ime, odnosno 36 karaktera za prezime.");
            else Notes(
                "1. U čipu lične karte za strance, podaci o imenu i prezimenu stranca ispisani su onako kako su ispisani na samom",
                "obrascu lične karte za stranca latiničnim pismom.",
                "2. Ako se ime ili prezime stranca sastoji od dve ili više reči čija dužina prelazi 30 karaktera za ime, odnosno 36",
                "karaktera za prezime, u čip se upisuje puno ime i prezime stranca, a na obrascu lične karte za stranca se upisuje do",
                "30 karaktera za ime, odnosno 36 karaktera za prezime.");
            _y += 9.7;
            Line(null);
        }

        private void Header(double titleY, double ruleY)
        {
            _y = 59.041;
            Line(0.83);
            Text("ČITAČ ELEKTRONSKE LIČNE KARTE: ŠTAMPA PODATAKA", TextLeftMargin + 1, titleY);
            _y = ruleY;
            Line(null);
        }

        private void Photo(double top)
        {
            var img = MainWindow.LoadImage(_p.Portrait);
            if (img != null)
            {
                var i = new Image { Source = img, Width = 119.9, Height = 159, Stretch = Stretch.Fill };
                Canvas.SetLeft(i, LeftMargin); Canvas.SetTop(i, top);
                _content.Children.Add(i);
            }
            var r = new System.Windows.Shapes.Rectangle { Width = 179 - LeftMargin, Height = 159, Stroke = Brushes.Black, StrokeThickness = 0.48 };
            Canvas.SetLeft(r, LeftMargin); Canvas.SetTop(r, top);
            _content.Children.Add(r);
            _lineWidth = 0.48;
        }

        private void Section(string title, bool first)
        {
            if (!first) { _y -= 8.67; Line(null); }
            _y += first ? 8 : 9;
            if (first) _fontSize = 11.1;
            Text(title, TextLeftMargin, _y);
            _y += 16;
            Line(null);
            _y += 9;
        }

        private void DocumentSection(bool withName)
        {
            Section("Podaci o dokumentu", false);
            var d = _p.Document;
            if (withName) Row("Naziv dokumenta:", d.DocumentName);
            Row("Dokument izdaje:", d.IssuingAuthority);
            Row("Broj dokumenta:", d.DocRegNo);
            Row("Datum izdavanja:", Date(d.IssuingDate));
            Row("Važi do:", Date(d.ExpiryDate));
        }

        private void PrintDate()
        {
            _y -= 8.67; Line(null);
            _y += 3; Line(null);
            _y += 9;
            Text("Datum štampe: " + DateTime.Now.ToString("dd.MM.yyyy.", CultureInfo.InvariantCulture), TextLeftMargin, _y);
            _y += 19;
        }

        private void Notes(params string[] lines)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) _y += 9.7;
                Text(lines[i], LeftMargin, _y);
            }
        }

        /// Label column 120 pt wide, value column 350 pt wide 128 pt to the right; wrapped lines 12 pt apart, rows 24.67 pt apart.
        private void Row(string label, string value)
        {
            double top = _y;
            var l = Wrap(label, 120); var v = Wrap(value ?? "", 350);
            for (int i = 0; i < l.Count; i++) Text(l[i], TextLeftMargin, top + i * 12);
            for (int i = 0; i < v.Count; i++) Text(v[i], TextLeftMargin + 128, top + i * 12);
            _y = top + (Math.Max(Math.Max(l.Count, v.Count), 1) - 1) * 12 + _rowStep;
            _rowCount++;
        }

        private void Text(string s, double x, double y)
        {
            var t = new TextBlock { Text = s, FontFamily = _face.FontFamily, FontSize = _fontSize, Foreground = Brushes.Black };
            Canvas.SetLeft(t, x); Canvas.SetTop(t, y);
            _content.Children.Add(t);
        }

        private void Line(double? width)
        {
            if (width.HasValue) _lineWidth = width.Value;
            _content.Children.Add(new System.Windows.Shapes.Line { X1 = LeftMargin, X2 = RightMargin, Y1 = _y, Y2 = _y, Stroke = Brushes.Black, StrokeThickness = _lineWidth });
        }

        private double Measure(string s) =>
#if LEGACY
            new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, _fontSize, Brushes.Black).WidthIncludingTrailingWhitespace;
#else
            new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, _fontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
#endif

        private List<string> Wrap(string s, double width)
        {
            var output = new List<string>();
            foreach (var para in s.Split('\n'))
            {
                var cur = "";
                foreach (var word in para.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var next = cur.Length == 0 ? word : cur + " " + word;
                    if (cur.Length > 0 && Measure(next) > width) { output.Add(cur); cur = word; }
                    else cur = next;
                }
                output.Add(cur);
            }
            return output;
        }

        private string AddressLabel =>
            string.Equals(_p.Variable.AddressLabel, "prebivalište", StringComparison.OrdinalIgnoreCase) ? "Prebivalište:" : "Prebivalište\ni adresa stana:";

        /// "MESTO, OPŠTINA, ULICA 12A/3/7"
        private string Address
        {
            get
            {
                var v = _p.Variable;
                var street = v.Street;
                if (v.HouseNumber.Length > 0 || v.HouseLetter.Length > 0 || v.Entrance.Length > 0)
                {
                    street += " " + v.HouseNumber + v.HouseLetter;
                    if (v.Floor.Length > 0) street += "/" + v.Floor;
                    if (v.ApartmentNumber.Length > 0) street += "/" + v.ApartmentNumber;
                }
                return Join(v.Place, v.Community, street);
            }
        }

        private static string Join(params string[] parts) =>
            string.Join(", ", parts.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0));

        /// "dd.MM.yyyy" -> "dd.MM.yyyy."; a date with year 0000 is "Nije dostupan".
        private static string Date(string s)
        {
            var parts = (s ?? "").TrimEnd('.').Split('.');
            if (parts.Length != 3 || parts[2].Length != 4) return s ?? "";
            if (parts[2] == "0000") return "Nije dostupan";
            return s.EndsWith(".") ? s : s + ".";
        }
    }
}

/// In-app print preview with Print / Save PDF buttons.
internal sealed class PreviewWindow : Window
{
    private readonly Func<double, double, FrameworkElement> _build;

    public PreviewWindow(Func<double, double, FrameworkElement> build)
    {
        _build = build;
        Title = $"{Loc.T("preview")} — {Loc.T("appTitle")}";
        Width = 760; Height = 860; MinWidth = 520; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        SetResourceReference(BackgroundProperty, "BgBrush");

        var dock = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 12, 16, 12) };
        DockPanel.SetDock(bar, Dock.Bottom);
        var print = Make("PrimaryButton", "", Loc.T("printCard")); print.Click += (_, _) => DoPrint();
        var pdf = Make("SecondaryButton", "", Loc.T("savePdf")); pdf.Click += (_, _) => DoPdf();
        var close = Make("SecondaryButton", "", Loc.T("close")); close.Click += (_, _) => Close();
        foreach (var b in new[] { close, pdf, print }) { b.Margin = new Thickness(8, 0, 0, 0); bar.Children.Add(b); }
        dock.Children.Add(bar);

        var page = build(793.7, 1122.5);
        var shadow = new Border { Child = new Viewbox { Child = page, Stretch = Stretch.Uniform }, Margin = new Thickness(24), Background = Brushes.White,
                                  Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.25 } };
        dock.Children.Add(shadow);
        Content = dock;
    }

    private Button Make(string style, string glyph, string text)
    {
        var b = new Button { Style = (Style)FindResource(style) };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var gl = MainWindow.Glyph(glyph, 15); gl.Margin = new Thickness(0, 1, 8, 0); sp.Children.Add(gl);
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        b.Content = sp;
        return b;
    }

    private void DoPrint()
    {
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;
        dlg.PrintVisual(_build(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight), "Super Čelik");
    }

    private void DoPdf()
    {
        var dlg = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", FileName = "SuperCelik.pdf", DefaultExt = ".pdf" };
        if (dlg.ShowDialog(this) == true) PdfWriter.SaveSheet(_build(793.7, 1122.5), dlg.FileName);
    }
}
