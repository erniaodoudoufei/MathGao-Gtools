using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Gtools.Core;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace Gtools.App;

internal static class Ui
{
    public static TextBlock Text(string value, double size=14, FontWeight? weight=null) => new() { Text=value,FontSize=size,FontWeight=weight??FontWeights.Normal,Margin=new Thickness(4),TextWrapping=TextWrapping.Wrap };
    public static Button Button(string label, RoutedEventHandler click) { var b=new Button{Content=label};b.Click+=click;return b; }
    /// <summary>
    /// 剪贴板同一时刻只能被一个程序打开，本程序自己的剪贴板历史也在监听；撞上占用时稍等重试，
    /// 仍然失败就返回 false，由调用方提示，而不是让异常从按钮回调里冒出去。
    /// </summary>
    public static bool CopyText(string? text)
    {
        if(string.IsNullOrEmpty(text))return false;
        for(var attempt=0;attempt<4;attempt++)
        {
            try{Clipboard.SetText(text);return true;}
            catch(System.Runtime.InteropServices.ExternalException){Thread.Sleep(40*(attempt+1));}
        }
        return false;
    }
    public static Window Window(string title,double w,double h) => new(){Title=$"Gtools · {title}",Width=w,Height=h,WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=new SolidColorBrush(Color.FromRgb(248,248,250))};
}

internal sealed class DashboardWindow : Window
{
    private readonly StackPanel _status = new();private readonly TextBlock _health=Ui.Text("正在检查模块健康状态…",12);
    public DashboardWindow(GtoolsSettings s, Action settings, Action vocab, Action clipboard, Action ocr, Action translate, Action longshot)
    {
        Title="Gtools";Width=660;Height=650;MinWidth=560;MinHeight=480;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var root=new DockPanel{Margin=new Thickness(20)};
        var app=ApplicationIdentity.Current;
        var head=new StackPanel();var titleRow=new StackPanel{Orientation=Orientation.Horizontal};
        titleRow.Children.Add(Ui.Text("Gtools",32,FontWeights.Bold));
        var versionText=Ui.Text(app.DisplayLabel,13,FontWeights.SemiBold);versionText.Foreground=new SolidColorBrush(Color.FromRgb(45,108,178));versionText.Margin=new Thickness(0);versionText.ToolTip=app.ExecutablePath;
        titleRow.Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(235,244,255)),BorderBrush=new SolidColorBrush(Color.FromRgb(148,188,226)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(7,1,7,1),Margin=new Thickness(10,8,0,8),Child=versionText});
        head.Children.Add(titleRow);head.Children.Add(Ui.Text("轻量主入口，功能按模块独立运行。",14));
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var actions=new WrapPanel{Margin=new Thickness(0,14,0,14)};
        actions.Children.Add(Ui.Button("截图 OCR  Alt+B",(_,_)=>ocr()));actions.Children.Add(Ui.Button("截图翻译  Alt+S",(_,_)=>translate()));
        actions.Children.Add(Ui.Button("聊天长截图",(_,_)=>longshot()));actions.Children.Add(Ui.Button("生词本",(_,_)=>vocab()));actions.Children.Add(Ui.Button("剪贴板",(_,_)=>clipboard()));actions.Children.Add(Ui.Button("设置",(_,_)=>settings()));
        DockPanel.SetDock(actions,Dock.Top);root.Children.Add(actions);_status.Children.Add(_health);root.Children.Add(new ScrollViewer{Content=_status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});Content=root;
        Refresh(s);
    }
    public void Refresh(GtoolsSettings s)
    {
        _status.Children.Clear();_status.Children.Add(Ui.Text("模块状态",19,FontWeights.SemiBold));
        Add("OCR / 翻译 / 生词本",s.OcrEnabled&&s.TranslationEnabled,"Alt+B / Alt+S；OCR Worker 首次运行会准备本地模型");
        Add("聊天长截图",s.LongShotEnabled,$"Alt+Shift+S；手动{(s.LongShotScrollUp?"向上":"向下")}滚动，逐帧确认接缝");
        Add("历史剪贴板",s.ClipboardEnabled,"Ctrl+~；SQLite FTS5，文字/富文本/图片");
        Add("性能悬浮条",s.MonitorEnabled,"上/下行、CPU、内存，每秒刷新");
        Add("待办清单",s.TodoEnabled,s.TodoExpanded?"拼在流量条上方；悬停一行可加粗、删除，⋯ 展开编辑和样式":"已折叠，点流量条右侧箭头或托盘菜单展开");
        _status.Children.Add(_health);
    }
    public void SetHealth((string Name,ModuleStatus Status)[] statuses)=>_health.Text="健康检查："+string.Join(" · ",statuses.Select(x=>$"{x.Name} {HealthMark(x.Status.Health)}"));
    private static string HealthMark(ModuleHealth health)=>health switch{ModuleHealth.Healthy=>"●",ModuleHealth.Degraded=>"▲",ModuleHealth.Failed=>"×",_=>"○"};
    private void Add(string name,bool enabled,string detail)
    {
        var border=new Border{Background=Brushes.White,CornerRadius=new CornerRadius(8),Margin=new Thickness(3),Padding=new Thickness(10)};
        var row=new StackPanel();row.Children.Add(Ui.Text((enabled?"●  ":"○  ")+name,15,FontWeights.SemiBold));row.Children.Add(Ui.Text(detail,12));border.Child=row;_status.Children.Add(border);
    }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e){e.Cancel=true;Hide();}
}

internal sealed class DiagnosticsWindow : Window
{
    private readonly TextBox _output=new(){AcceptsReturn=true,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Func<Task<IReadOnlyDictionary<string,ModuleStatus>>> _health;
    public DiagnosticsWindow(string dataRoot,string? logPath,Func<Task<IReadOnlyDictionary<string,ModuleStatus>>> health)
    {
        _health=health;Title="Gtools · 桌面测试工具";Width=760;Height=520;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var root=new DockPanel{Margin=new Thickness(12)};var top=new WrapPanel();top.Children.Add(Ui.Button("刷新模块健康",async(_,_)=>await RefreshHealth()));top.Children.Add(Ui.Button("写入剪贴板格式探针",(_,_)=>ClipboardProbe()));top.Children.Add(Ui.Button("打开测试数据目录",(_,_)=>Process.Start(new ProcessStartInfo("explorer.exe",dataRoot){UseShellExecute=true})));
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);root.Children.Add(_output);Content=root;Loaded+=async(_,_)=>{Append($"数据目录：{dataRoot}\n诊断日志：{logPath??"未启用"}");await RefreshHealth();};
    }
    private async Task RefreshHealth(){var health=await _health();Append(string.Join(Environment.NewLine,health.Select(x=>$"{x.Key}: {x.Value.Health} · {x.Value.Message}")));}
    private void ClipboardProbe()
    {
        var data=new DataObject();data.SetText("Gtools Unicode 剪贴板验收 12345",TextDataFormat.UnicodeText);data.SetData(DataFormats.Html,"Version:0.9\r\nStartHTML:00000097\r\nEndHTML:00000144\r\nStartFragment:00000131\r\nEndFragment:00000136\r\n<html><body><!--StartFragment--><b>Gtools</b><!--EndFragment--></body></html>");data.SetData(DataFormats.Rtf,"{\\rtf1\\ansi Gtools RTF}");Clipboard.SetDataObject(data,true);Append("已写入 Unicode + HTML + RTF 探针；可用 Ctrl+~ 验证记录与恢复。 ");
    }
    private void Append(string text){_output.AppendText((string.IsNullOrEmpty(_output.Text)?"":Environment.NewLine+Environment.NewLine)+text);_output.ScrollToEnd();}
}

internal static class TranslationVisualStyle
{
    public const double BodyFontSize=17;
    public const double BodyLineHeight=25;
    public const double CompareFontSize=15.5;
    public static FontFamily FontFor(string language)=>new(IsChinese(language)?"Microsoft YaHei UI":"Segoe UI");
    public static string LanguageName(string language)=>language switch
    {
        "zh-CN" or "zh" or "zh-Hans"=>"中文",
        "en"=>"English",
        "auto" or ""=>"自动识别",
        _=>language
    };
    private static bool IsChinese(string language)=>language.StartsWith("zh",StringComparison.OrdinalIgnoreCase);
}

internal sealed class TranslationWindow : Window
{
    private static readonly Brush MainText=new SolidColorBrush(Color.FromRgb(31,41,55));
    private static readonly Brush SourceAccent=new SolidColorBrush(Color.FromRgb(45,108,178));
    private static readonly Brush TargetAccent=new SolidColorBrush(Color.FromRgb(38,125,91));
    private static readonly Brush SourceTint=new SolidColorBrush(Color.FromRgb(235,244,255));
    private static readonly Brush TargetTint=new SolidColorBrush(Color.FromRgb(235,249,242));
    private readonly TextBox _source=CreateBodyBox();
    private readonly TextBox _target=CreateBodyBox();
    private readonly TextBlock _sourceTitle=Ui.Text("原文",14.5,FontWeights.SemiBold);
    private readonly TextBlock _targetTitle=Ui.Text("译文",14.5,FontWeights.SemiBold);
    private readonly TextBlock _meta=Ui.Text("",13.5,FontWeights.Medium);
    private readonly Border _metaHost=new(){CornerRadius=new CornerRadius(7),Padding=new Thickness(10,7,10,7),Margin=new Thickness(0,0,0,10),BorderThickness=new Thickness(1)};
    private readonly StackPanel _compare=new();
    private readonly ScrollViewer _compareHost;
    private readonly Button _googleRetry;
    private readonly Button _youdaoRetry;
    private readonly Button _aiRetry;
    private readonly Button _layoutToggle;
    private string _sl="auto",_tl="zh-CN";
    private bool _started,_closed,_showingRawLines;
    // 每发起一次翻译加一；等待期间又点了重试、交换语言或换通道时，旧请求回来的结果不能盖掉新的。
    private int _requestVersion;
    private readonly string _paragraphSource,_rawSource;
    private readonly Func<bool> _aiAvailable;
    private readonly Func<string,string,string,string,Task<TranslationResult>> _run;
    private readonly Func<string,string,string,Task<IReadOnlyList<ProviderOutcome>>> _compareAll;
    private TextBox? _lookupSelectionBox;
    private DictionaryLookupWindow? _lookupWindow;

    /// <param name="rawSource">OCR 逐行输出的原文；与 <paramref name="source"/>（已合并折行）不同时提供切换按钮。</param>
    /// <param name="aiAvailable">是否已经填写 AI 接口的 Key；填了才在失败时提供“改用 AI 接口”。</param>
    public TranslationWindow(string source,string sl,string tl,
        Func<string,string,string,string,Task<TranslationResult>> run,
        Func<string,string,string,Task<IReadOnlyList<ProviderOutcome>>> compareAll,
        Action<string,string,string> saveWord,string? rawSource=null,Func<bool>? aiAvailable=null,
        Func<string,CancellationToken,Task<DictionaryLookup>>? lookupWord=null,
        Action<Window,DictionaryLookup,string>? saveLookup=null)
    {
        _run=run;_compareAll=compareAll;_sl=sl;_tl=tl;_paragraphSource=source;_rawSource=rawSource??source;_aiAvailable=aiAvailable??(()=>false);
        Title="Gtools · 截图翻译";Width=900;Height=620;MinWidth=760;MinHeight=500;Topmost=true;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=new SolidColorBrush(Color.FromRgb(247,248,250));
        UseLayoutRounding=true;SnapsToDevicePixels=true;TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        _source.Text=source;_target.Text="";_metaHost.Child=_meta;SetWorking("OCR 已完成，正在翻译…");UpdateLanguageVisuals();
        _compareHost=new ScrollViewer{Content=_compare,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Visibility=Visibility.Collapsed,MaxHeight=190,Margin=new Thickness(0,10,0,0)};

        var grid=new Grid{Margin=new Thickness(16)};
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new());
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=new GridLength(12)});grid.ColumnDefinitions.Add(new());
        Grid.SetColumnSpan(_metaHost,3);grid.Children.Add(_metaHost);
        var sourceCard=CreateCard(_sourceTitle,_source,SourceAccent,SourceTint);
        var targetCard=CreateCard(_targetTitle,_target,TargetAccent,TargetTint);
        Grid.SetRow(sourceCard,1);Grid.SetColumn(sourceCard,0);grid.Children.Add(sourceCard);
        Grid.SetRow(targetCard,1);Grid.SetColumn(targetCard,2);grid.Children.Add(targetCard);
        Grid.SetRow(_compareHost,2);Grid.SetColumnSpan(_compareHost,3);grid.Children.Add(_compareHost);

        var bar=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        bar.Children.Add(ActionButton("复制原文",(_,_)=>Copy(_source.Text)));
        bar.Children.Add(ActionButton("复制译文",(_,_)=>Copy(_target.Text)));
        bar.Children.Add(ActionButton("交换语言",async(_,_)=>await SwapLanguagesAsync()));
        bar.Children.Add(ActionButton("重试",async(_,_)=>await RetryAsync()));
        bar.Children.Add(ActionButton("多引擎对照",async(_,_)=>await CompareAsync()));
        if (lookupWord is not null && saveLookup is not null) WireDictionaryLookup(bar,lookupWord,saveLookup);
        bar.Children.Add(ActionButton("加入生词本",(_,_)=>saveWord(_source.SelectedText.Length>0?_source.SelectedText:_source.Text,_target.Text,_source.Text)));
        // 合并折行是按版面推断的，列表之类偶尔会并错；这个按钮一键退回 OCR 的逐行原文再翻一次。
        _layoutToggle=ActionButton(RawLinesLabel,async(_,_)=>await ToggleLayoutAsync());
        _layoutToggle.ToolTip="截图里一句话折成多行时，默认先合并成整句再翻译。合并得不对时点这里，按 OCR 识别到的每一行分别翻译。";
        _layoutToggle.Visibility=HasDistinctRawLines(_paragraphSource,_rawSource)?Visibility.Visible:Visibility.Collapsed;bar.Children.Add(_layoutToggle);
        _googleRetry=ActionButton("已换代理节点，重试 Google",async(_,_)=>await RetryAsync(TranslationRouter.GoogleRecheck));_googleRetry.Visibility=Visibility.Collapsed;bar.Children.Add(_googleRetry);
        _aiRetry=ActionButton("改用 AI 接口",async(_,_)=>await RetryAsync(OpenAiTranslationProvider.ProviderId));_aiRetry.Visibility=Visibility.Collapsed;bar.Children.Add(_aiRetry);
        _youdaoRetry=ActionButton("改用有道",async(_,_)=>await RetryAsync("youdao-web"));_youdaoRetry.Visibility=Visibility.Collapsed;bar.Children.Add(_youdaoRetry);
        Grid.SetRow(bar,3);Grid.SetColumnSpan(bar,3);grid.Children.Add(bar);Content=grid;
        Loaded+=async(_,_)=>{if(_started)return;_started=true;await RetryAsync();};
        Closed+=(_,_)=>{_closed=true;_lookupWindow?.CancelLookup();};
    }

    private void WireDictionaryLookup(Panel bar, Func<string,CancellationToken,Task<DictionaryLookup>> lookup,
        Action<Window,DictionaryLookup,string> save)
    {
        async Task LookupAsync(TextBox box)
        {
            var word=DictionaryLookupWindow.SelectedWord(box.SelectedText);
            if (word is null)
            {
                new ToastWindow("请在原文或译文中选中一个英文单词。").Show();
                return;
            }
            var context=_source.Text;
            if (_lookupWindow is null)
            {
                var window=new DictionaryLookupWindow(lookup,save){Owner=this,WindowStartupLocation=WindowStartupLocation.Manual};
                window.Left=Left+Math.Max(0,ActualWidth-window.Width-12);
                window.Top=Top+56;
                window.Height=Math.Min(window.Height,Math.Max(window.MinHeight,ActualHeight-68));
                window.Closed+=(_,_)=>_lookupWindow=null;
                _lookupWindow=window;
                window.Show();
            }
            _lookupWindow.Activate();
            await _lookupWindow.QueryAsync(word,context);
        }

        foreach (var box in new[]{_source,_target})
        {
            box.GotKeyboardFocus+=(_,_)=>_lookupSelectionBox=box;
            var menu=new ContextMenu();
            var search=new MenuItem{Header="查词"};
            search.Click+=async(_,_)=>await LookupAsync(box);
            menu.Items.Add(search);
            menu.Items.Add(new Separator());
            foreach (var command in new[]{ApplicationCommands.Undo,ApplicationCommands.Redo,ApplicationCommands.Cut,
                ApplicationCommands.Copy,ApplicationCommands.Paste,ApplicationCommands.SelectAll})
                menu.Items.Add(new MenuItem{Command=command,CommandTarget=box});
            box.ContextMenu=menu;
        }
        var button=ActionButton("查词",async(_,_)=>await LookupAsync(_lookupSelectionBox??_source));
        button.ToolTip="选中一个英文单词后查看词典释义";
        bar.Children.Add(button);
    }

    internal const string RawLinesLabel="按原始换行",ParagraphLabel="合并换行";
    internal static bool HasDistinctRawLines(string paragraphs,string rawLines)=>
        !string.Equals(paragraphs.ReplaceLineEndings("\n").Trim(),rawLines.ReplaceLineEndings("\n").Trim(),StringComparison.Ordinal);

    private void Copy(string text)
    {
        if(string.IsNullOrEmpty(text))return;
        if(!Ui.CopyText(text))SetError("剪贴板正被其他程序占用，没有复制成功，请再点一次。");
    }

    private async Task SwapLanguagesAsync()
    {
        (_sl,_tl)=(_tl,_sl);
        // 译文还是空的（没翻出来或刚失败）时只换方向：把空译文换到原文那边，原文就丢了。
        if(!string.IsNullOrWhiteSpace(_target.Text))
        {
            (_source.Text,_target.Text)=(_target.Text,_source.Text);
            // 原文框里现在是上一次的译文，两种换行版本都不再对应它。
            _layoutToggle.Visibility=Visibility.Collapsed;
        }
        UpdateLanguageVisuals();await RetryAsync();
    }

    private async Task ToggleLayoutAsync()
    {
        _showingRawLines=!_showingRawLines;
        _source.Text=_showingRawLines?_rawSource:_paragraphSource;
        _layoutToggle.Content=_showingRawLines?ParagraphLabel:RawLinesLabel;
        await RetryAsync();
    }

    private static TextBox CreateBodyBox()
    {
        var box=new TextBox
        {
            AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            BorderThickness=new Thickness(0),Background=Brushes.White,Foreground=MainText,FontSize=TranslationVisualStyle.BodyFontSize,
            Padding=new Thickness(12,10,12,12)
        };
        SpellCheck.SetIsEnabled(box,false);
        TextBlock.SetLineHeight(box,TranslationVisualStyle.BodyLineHeight);
        TextBlock.SetLineStackingStrategy(box,LineStackingStrategy.BlockLineHeight);
        return box;
    }

    private static Border CreateCard(TextBlock title,TextBox body,Brush accent,Brush tint)
    {
        title.Foreground=accent;title.Margin=new Thickness(2,0,0,0);
        var header=new Border{Background=tint,Padding=new Thickness(10,8,10,8),CornerRadius=new CornerRadius(8,8,0,0),Child=title};
        DockPanel.SetDock(header,Dock.Top);
        var content=new DockPanel();content.Children.Add(header);content.Children.Add(body);
        return new Border{Background=Brushes.White,BorderBrush=accent,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),ClipToBounds=true,Child=content};
    }

    private static Button ActionButton(string label,RoutedEventHandler click)
    {
        var button=Ui.Button(label,click);button.FontSize=13.5;button.Padding=new Thickness(12,6,12,6);button.Margin=new Thickness(0,0,7,0);button.MinHeight=34;return button;
    }

    private void UpdateLanguageVisuals()
    {
        _source.FontFamily=TranslationVisualStyle.FontFor(_sl);_target.FontFamily=TranslationVisualStyle.FontFor(_tl);
        _sourceTitle.Text=$"原文  ·  {TranslationVisualStyle.LanguageName(_sl)}";
        _targetTitle.Text=$"译文  ·  {TranslationVisualStyle.LanguageName(_tl)}";
    }

    private string Meta(TranslationResult r)=>$"{TranslationVisualStyle.LanguageName(_sl)} → {TranslationVisualStyle.LanguageName(_tl)}   ·   {r.Provider}   ·   {r.Elapsed.TotalSeconds:0.0}s"+(r.IsUnofficial?"   ·   非官方通道可能失效":"")+(r.Note is null?"":"   ·   "+r.Note);
    private void SetMeta(TranslationResult result){var notable=result.IsUnofficial||result.Note is not null;_meta.Text=Meta(result);SetMetaColors(notable?Color.FromRgb(255,248,231):Color.FromRgb(238,246,255),notable?Color.FromRgb(218,151,36):Color.FromRgb(80,133,190));}
    private void SetWorking(string message){_meta.Text=message;SetMetaColors(Color.FromRgb(238,246,255),Color.FromRgb(80,133,190));}
    private void SetError(string message){_meta.Text=message;SetMetaColors(Color.FromRgb(255,239,239),Color.FromRgb(190,70,70));_meta.Foreground=Brushes.Firebrick;}
    private void SetMetaColors(Color background,Color border){_metaHost.Background=new SolidColorBrush(background);_metaHost.BorderBrush=new SolidColorBrush(border);_meta.Foreground=MainText;}

    private async Task RetryAsync(string mode=TranslationRouter.Default)
    {
        var version=++_requestVersion;
        _googleRetry.Visibility=Visibility.Collapsed;_youdaoRetry.Visibility=Visibility.Collapsed;_aiRetry.Visibility=Visibility.Collapsed;
        if(string.IsNullOrWhiteSpace(_source.Text)){SetError("原文是空的，没有可翻译的内容。");return;}
        try
        {
            SetWorking("正在翻译…");var r=await _run(_source.Text,_sl,_tl,mode);
            if(version!=_requestVersion||_closed)return;
            _target.Text=r.Text;SetMeta(r);
        }
        catch(Exception ex)
        {
            DiagnosticLog.Write("translation","provider.failed",ex.Message,"Warning");
            if(version!=_requestVersion||_closed)return;
            SetError(ex.Message);
            var recovery=TranslationRecoveryPolicy.For(ex);
            _googleRetry.Visibility=recovery.ShowGoogleNetworkRetry?Visibility.Visible:Visibility.Collapsed;
            _youdaoRetry.Visibility=recovery.ShowManualYoudao?Visibility.Visible:Visibility.Collapsed;
            _aiRetry.Visibility=TranslationRecoveryPolicy.OfferAiInterface(ex,_aiAvailable())?Visibility.Visible:Visibility.Collapsed;
        }
    }

    /// <summary>所有可用引擎并发跑一遍，逐条列出来对照，某一路失败只显示该路的错误。</summary>
    private async Task CompareAsync()
    {
        SetWorking("正在向所有可用引擎请求…");_compare.Children.Clear();_compareHost.Visibility=Visibility.Visible;
        try
        {
            var results=await _compareAll(_source.Text,_sl,_tl);
            _compare.Children.Clear();
            foreach(var outcome in results)
            {
                var card=new Border{Background=Brushes.White,BorderBrush=new SolidColorBrush(Color.FromRgb(218,224,232)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Padding=new Thickness(11),Margin=new Thickness(0,0,0,7)};
                var stack=new StackPanel();
                var heading=Ui.Text(outcome.Provider+(outcome.Error is null?$" · {outcome.Elapsed.TotalSeconds:0.0}s":" · 失败"),13.5,FontWeights.SemiBold);heading.Foreground=outcome.Error is null?TargetAccent:Brushes.Firebrick;stack.Children.Add(heading);
                var body=Ui.Text(outcome.Error??outcome.Text,TranslationVisualStyle.CompareFontSize);body.FontFamily=TranslationVisualStyle.FontFor(outcome.Error is null?_tl:_sl);body.Foreground=outcome.Error is null?MainText:Brushes.Firebrick;
                body.TextWrapping=TextWrapping.Wrap;TextBlock.SetLineHeight(body,23);stack.Children.Add(body);
                if(outcome.Error is null)
                {
                    var use=ActionButton("采用这条译文",(_,_)=>{_target.Text=outcome.Text;SetWorking($"{TranslationVisualStyle.LanguageName(_sl)} → {TranslationVisualStyle.LanguageName(_tl)}   ·   已采用 {outcome.Provider}");});
                    use.HorizontalAlignment=HorizontalAlignment.Left;stack.Children.Add(use);
                }
                card.Child=stack;_compare.Children.Add(card);
            }
            var ok=results.Count(x=>x.Error is null);
            SetWorking($"{TranslationVisualStyle.LanguageName(_sl)} → {TranslationVisualStyle.LanguageName(_tl)}   ·   对照完成，{ok}/{results.Count} 个引擎返回结果");
        }
        catch(Exception ex){SetError(ex.Message);}
    }
}

internal sealed record ProviderOutcome(string Provider,string Text,TimeSpan Elapsed,string? Error);

internal readonly record struct TranslationRecoveryActions(bool ShowGoogleNetworkRetry,bool ShowManualYoudao);
internal static class TranslationRecoveryPolicy
{
    internal static TranslationRecoveryActions For(Exception error)=>error switch
    {
        TranslationProviderException{ProviderId:"google-web",Kind:TranslationFailureKind.Network or TranslationFailureKind.Timeout or TranslationFailureKind.Forbidden or TranslationFailureKind.TooManyRequests or TranslationFailureKind.Server}=>new(true,true),
        TranslationProviderException{ProviderId:"google-web"}=>new(false,true),
        // AI 接口失败时有道仍是可手动选择的免费出路；有道自己失败就不再推荐它。
        TranslationProviderException{ProviderId:OpenAiTranslationProvider.ProviderId}=>new(false,true),
        _=>new(false,false)
    };
    /// <summary>已经填了 Key、且这次失败的不是 AI 接口本身时，提供手动改用它的按钮。</summary>
    internal static bool OfferAiInterface(Exception error,bool hasApiKey)=>
        hasApiKey&&error is not TranslationProviderException{ProviderId:OpenAiTranslationProvider.ProviderId};
}

internal sealed class OcrEditorWindow : Window
{
    public OcrEditorWindow(string text)
    {
        Title="Gtools · OCR 校对";Width=620;Height=430;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var box=new TextBox{Text=text,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(10)};
        var root=new DockPanel();var bar=new StackPanel{Orientation=Orientation.Horizontal};bar.Children.Add(Ui.Button("复制",(_,_)=>Ui.CopyText(box.Text)));bar.Children.Add(Ui.Button("关闭",(_,_)=>Close()));DockPanel.SetDock(bar,Dock.Bottom);root.Children.Add(bar);root.Children.Add(box);Content=root;
    }
}

internal sealed class VocabularyWindow : Window
{
    private readonly LocalDatabase _db;private readonly DictionaryService _dictionary;
    private readonly DataGrid _grid=new(){AutoGenerateColumns=false,IsReadOnly=true,SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
        CanUserSortColumns=true,RowHeight=30,BorderThickness=new Thickness(0)};
    private readonly TextBox _search=new(){Width=220,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(4,3,4,3)};
    private readonly ComboBox _tagFilter=new(){Width=130,Margin=new Thickness(4,0,4,0)};
    private readonly TextBlock _detail=Ui.Text("",13);
    private readonly TextBlock _count=Ui.Text("",12);
    private bool _suppress;

    public VocabularyWindow(LocalDatabase db,DictionaryService dictionary)
    {
        _db=db;_dictionary=dictionary;Title="Gtools · 英语生词本";Width=1000;Height=620;MinWidth=760;MinHeight=460;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=new SolidColorBrush(Color.FromRgb(248,248,250));

        Column("单词",nameof(VocabularyEntry.Word),150,FontWeights.SemiBold);
        Column("音标",nameof(VocabularyEntry.Phonetic),160);
        Column("释义",nameof(VocabularyEntry.Meaning),330);
        Column("标签",nameof(VocabularyEntry.Tags),130);
        _grid.Columns.Add(new DataGridTextColumn{Header="熟练度",Width=70,Binding=new System.Windows.Data.Binding(nameof(VocabularyEntry.Familiarity)){Converter=new StarsConverter()}});
        _grid.Columns.Add(new DataGridTextColumn{Header="加入时间",Width=110,Binding=new System.Windows.Data.Binding(nameof(VocabularyEntry.CreatedAt)){StringFormat="yyyy-MM-dd"}});

        var root=new DockPanel{Margin=new Thickness(12)};
        var top=new WrapPanel{Margin=new Thickness(0,0,0,8)};
        _search.TextChanged+=(_,_)=>Refresh();
        _tagFilter.SelectionChanged+=(_,_)=>{if(!_suppress)Refresh();};
        top.Children.Add(Ui.Text("搜索",12));top.Children.Add(_search);
        top.Children.Add(Ui.Text("标签",12));top.Children.Add(_tagFilter);
        top.Children.Add(Ui.Button("新增",(_,_)=>Edit(null)));
        top.Children.Add(Ui.Button("编辑",(_,_)=>Edit(Selected)));
        top.Children.Add(Ui.Button("重新查词",async(_,_)=>await RefetchAsync()));
        top.Children.Add(Ui.Button("删除",(_,_)=>Delete()));
        top.Children.Add(Ui.Button("背单词",(_,_)=>Review()));
        top.Children.Add(Ui.Button("导出 CSV",(_,_)=>Export()));
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        DockPanel.SetDock(_count,Dock.Bottom);root.Children.Add(_count);

        _detail.Margin=new Thickness(12);
        var detail=new Border{Background=Brushes.White,CornerRadius=new CornerRadius(8),Margin=new Thickness(10,0,0,0),
            Child=new ScrollViewer{Content=_detail,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},Width=300};
        DockPanel.SetDock(detail,Dock.Right);root.Children.Add(detail);
        root.Children.Add(new Border{Background=Brushes.White,CornerRadius=new CornerRadius(8),Padding=new Thickness(4),Child=_grid});

        _grid.SelectionChanged+=(_,_)=>ShowDetail(Selected);
        _grid.MouseDoubleClick+=(_,_)=>Edit(Selected);
        Content=root;Refresh();
    }

    private VocabularyEntry? Selected=>_grid.SelectedItem as VocabularyEntry;

    private void Column(string header,string path,double width,FontWeight? weight=null)
    {
        var column=new DataGridTextColumn{Header=header,Width=width,Binding=new System.Windows.Data.Binding(path)};
        if(weight is not null)column.FontWeight=weight.Value;
        column.ElementStyle=new Style(typeof(TextBlock));
        column.ElementStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        column.ElementStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center));
        _grid.Columns.Add(column);
    }

    private void Refresh()
    {
        var all=_db.SearchVocabulary(_search.Text);
        var tags=all.SelectMany(x=>SplitTags(x.Tags)).Distinct().OrderBy(x=>x).ToList();
        var selectedTag=_tagFilter.SelectedItem as string;
        _suppress=true;
        _tagFilter.ItemsSource=new[]{"全部标签"}.Concat(tags).ToArray();
        _tagFilter.SelectedItem=selectedTag is not null&&(selectedTag=="全部标签"||tags.Contains(selectedTag))?selectedTag:"全部标签";
        _suppress=false;
        var filter=_tagFilter.SelectedItem as string;
        var rows=filter is null or "全部标签"?all:all.Where(x=>SplitTags(x.Tags).Contains(filter,StringComparer.OrdinalIgnoreCase)).ToList();
        _grid.ItemsSource=rows;
        _count.Text=$"共 {all.Count} 个生词，当前显示 {rows.Count} 个。双击一行可编辑；熟练度由“背单词”累计。";
        ShowDetail(Selected);
    }

    private static string[] SplitTags(string tags)=>tags.Split(new[]{',','，',';','；',' '},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);

    private void ShowDetail(VocabularyEntry? item)
    {
        if(item is null){_detail.Text="选中一个生词查看详情。";return;}
        var sb=new StringBuilder();
        sb.AppendLine(item.Word);
        if(item.Phonetic.Length>0)sb.AppendLine(item.Phonetic);
        sb.AppendLine();
        if(item.Meaning.Length>0){sb.AppendLine("释义");sb.AppendLine(item.Meaning);sb.AppendLine();}
        if(item.Context.Length>0){sb.AppendLine("原句");sb.AppendLine(item.Context);sb.AppendLine();}
        if(item.Notes.Length>0){sb.AppendLine("例句 / 备注");sb.AppendLine(item.Notes);sb.AppendLine();}
        if(item.Tags.Length>0)sb.AppendLine("标签："+item.Tags);
        sb.AppendLine($"熟练度：{new string('★',item.Familiarity)}{new string('☆',5-item.Familiarity)}");
        if(item.LastReviewed is {} reviewed)sb.AppendLine($"上次复习：{reviewed:yyyy-MM-dd HH:mm}");
        _detail.Text=sb.ToString();
    }

    private void Edit(VocabularyEntry? item)
    {
        var d=new VocabularyEditWindow(item,_dictionary){Owner=this};
        if(d.ShowDialog()!=true)return;
        if(item is null)_db.AddVocabulary(d.Word,d.Meaning,d.Context,d.Tags,d.Notes,d.Phonetic);
        else _db.UpdateVocabulary(item with{Word=d.Word,Meaning=d.Meaning,Context=d.Context,Tags=d.Tags,Notes=d.Notes,Phonetic=d.Phonetic});
        Refresh();
    }

    /// <summary>给以前只存了译文、没有音标和例句的老生词补齐词典信息。</summary>
    private async Task RefetchAsync()
    {
        if(Selected is not {} item)return;
        _count.Text=$"正在查询 {item.Word} …";
        var lookup=await _dictionary.LookupAsync(item.Word);
        if(lookup.IsEmpty){_count.Text=$"没有查到 {item.Word}，可能不是英文单词或接口暂时不可用。";return;}
        _db.UpdateVocabulary(item with
        {
            Phonetic=lookup.Phonetic.Length>0?lookup.Phonetic:item.Phonetic,
            Meaning=lookup.Meaning.Length>0?lookup.Meaning:item.Meaning,
            Tags=item.Tags.Length>0?item.Tags:string.Join(',',lookup.Tags),
            Notes=item.Notes.Length>0?item.Notes:VocabularyEditWindow.FormatExamples(lookup)
        });
        Refresh();
    }

    private void Delete()
    {
        if(Selected is not {} item)return;
        if(MessageBox.Show($"删除生词 {item.Word}？","Gtools",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        _db.DeleteVocabulary(item.Id);Refresh();
    }

    private void Review()
    {
        var items=(_grid.ItemsSource as IEnumerable<VocabularyEntry>)?.ToList()??new List<VocabularyEntry>();
        if(items.Count==0){MessageBox.Show("当前列表没有可复习的生词。","Gtools");return;}
        new VocabularyReviewWindow(items,_db){Owner=this}.ShowDialog();Refresh();
    }

    private void Export()
    {
        var d=new SaveFileDialog{Filter="CSV 文件|*.csv",FileName=$"Gtools-vocabulary-{DateTime.Now:yyyyMMdd}.csv"};if(d.ShowDialog()!=true)return;
        var sb=new StringBuilder("Word,Phonetic,Meaning,Context,Tags,Notes,Familiarity,CreatedAt\r\n");
        foreach(var x in _db.SearchVocabulary())
            sb.AppendLine(string.Join(',',new[]{x.Word,x.Phonetic,x.Meaning,x.Context,x.Tags,x.Notes,x.Familiarity.ToString(CultureInfo.InvariantCulture),x.CreatedAt.ToString("O")}.Select(Csv)));
        File.WriteAllText(d.FileName,sb.ToString(),new UTF8Encoding(true));
    }
    private static string Csv(string s)=>$"\"{s.Replace("\"","\"\"")}\"";

    private sealed class StarsConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)
        {
            var n=Math.Clamp(value is int i?i:0,0,5);return new string('★',n)+new string('☆',5-n);
        }
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>0;
    }
}

internal sealed class VocabularyEditWindow : Window
{
    private readonly TextBox _word=new(),_phonetic=new(),_meaning=new(),_context=new(),_tags=new(),_notes=new();
    private readonly TextBlock _status=Ui.Text("",12);
    private readonly DictionaryService _dictionary;

    public string Word=>_word.Text.Trim();public string Phonetic=>_phonetic.Text.Trim();public string Meaning=>_meaning.Text.Trim();
    public string Context=>_context.Text.Trim();public string Tags=>_tags.Text.Trim();public string Notes=>_notes.Text.Trim();

    public VocabularyEditWindow(VocabularyEntry? entry,DictionaryService dictionary,DictionaryLookup? prefill=null)
    {
        _dictionary=dictionary;Title="Gtools · 生词";Width=560;Height=610;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        _meaning.AcceptsReturn=true;_meaning.Height=76;_meaning.TextWrapping=TextWrapping.Wrap;
        _context.AcceptsReturn=true;_context.Height=54;_context.TextWrapping=TextWrapping.Wrap;
        _notes.AcceptsReturn=true;_notes.Height=96;_notes.TextWrapping=TextWrapping.Wrap;
        _notes.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;

        if(entry is not null)
        {
            _word.Text=entry.Word;_phonetic.Text=entry.Phonetic;_meaning.Text=entry.Meaning;
            _context.Text=entry.Context;_tags.Text=entry.Tags;_notes.Text=entry.Notes;
        }
        if(prefill is not null)Apply(prefill,overwrite:false);

        var panel=new StackPanel{Margin=new Thickness(14)};
        Field(panel,"单词 / 短语",_word);
        var lookupBar=new WrapPanel();
        lookupBar.Children.Add(Ui.Button("查词并填充",async(_,_)=>await LookupAsync(true)));
        lookupBar.Children.Add(Ui.Button("只补空白项",async(_,_)=>await LookupAsync(false)));
        lookupBar.Children.Add(_status);
        panel.Children.Add(lookupBar);
        Field(panel,"音标",_phonetic);
        Field(panel,"释义",_meaning);
        Field(panel,"原句（截图/翻译时的上下文）",_context);
        Field(panel,"标签（逗号分隔，查词会自动带上考试标签）",_tags);
        Field(panel,"例句 / 备注",_notes);

        var bar=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,8,0,0)};
        bar.Children.Add(Ui.Button("保存",(_,_)=>{if(Word.Length>0)DialogResult=true;else _status.Text="单词不能为空。";}));
        bar.Children.Add(Ui.Button("取消",(_,_)=>DialogResult=false));
        panel.Children.Add(bar);
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};

        // 新建且已经填了单词（例如从翻译窗口带过来）时自动查一次，省一次点击。
        if(entry is null&&prefill is null&&Word.Length>0)Loaded+=async(_,_)=>await LookupAsync(false);
    }

    private static void Field(Panel panel,string label,TextBox box)
    {
        panel.Children.Add(Ui.Text(label,12));box.Margin=new Thickness(4,0,4,6);panel.Children.Add(box);
    }

    private async Task LookupAsync(bool overwrite)
    {
        if(Word.Length==0){_status.Text="先填单词。";return;}
        _status.Text="查询中…";
        var lookup=await _dictionary.LookupAsync(Word);
        if(lookup.IsEmpty){_status.Text="没查到，可能不是英文单词或接口暂时不可用。";return;}
        Apply(lookup,overwrite);
        _status.Text=lookup.Sources.Length>0?"来源："+string.Join(" + ",lookup.Sources):"已填充";
    }

    private void Apply(DictionaryLookup lookup,bool overwrite)
    {
        Set(_phonetic,lookup.Phonetic,overwrite);
        Set(_meaning,lookup.Meaning,overwrite);
        Set(_tags,string.Join(',',lookup.Tags),overwrite);
        Set(_notes,FormatExamples(lookup),overwrite);
    }

    private static void Set(TextBox box,string value,bool overwrite)
    {
        if(value.Length==0)return;
        if(overwrite||box.Text.Trim().Length==0)box.Text=value;
    }

    public static string FormatExamples(DictionaryLookup lookup)
    {
        var sb=new StringBuilder();
        foreach(var example in lookup.Examples)
        {
            sb.AppendLine(example.Source);
            if(example.Translation.Length>0)sb.AppendLine(example.Translation);
            sb.AppendLine();
        }
        if(lookup.EnglishDefinition.Length>0){sb.AppendLine("英英释义");sb.AppendLine(lookup.EnglishDefinition);}
        return sb.ToString().Trim();
    }
}

/// <summary>抽卡式复习：先只看单词，想不起来再翻面，认识/不认识会累计熟练度。</summary>
internal sealed class VocabularyReviewWindow : Window
{
    private readonly List<VocabularyEntry> _items;private readonly LocalDatabase _db;
    private readonly TextBlock _word=Ui.Text("",34,FontWeights.Bold);
    private readonly TextBlock _phonetic=Ui.Text("",15);
    private readonly TextBlock _back=Ui.Text("",14);
    private readonly TextBlock _progress=Ui.Text("",12);
    private readonly Button _flip;
    private int _index;private bool _revealed;private int _known;

    public VocabularyReviewWindow(IEnumerable<VocabularyEntry> items,LocalDatabase db)
    {
        _db=db;_items=items.OrderBy(x=>x.Familiarity).ThenBy(_=>Guid.NewGuid()).ToList();
        Title="Gtools · 背单词";Width=560;Height=470;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=new SolidColorBrush(Color.FromRgb(248,248,250));

        var panel=new StackPanel{Margin=new Thickness(20)};
        _word.HorizontalAlignment=HorizontalAlignment.Center;_phonetic.HorizontalAlignment=HorizontalAlignment.Center;
        _back.Visibility=Visibility.Collapsed;
        panel.Children.Add(_progress);panel.Children.Add(_word);panel.Children.Add(_phonetic);
        panel.Children.Add(new Border{Background=Brushes.White,CornerRadius=new CornerRadius(8),Padding=new Thickness(12),Margin=new Thickness(0,10,0,10),
            Child=new ScrollViewer{Content=_back,Height=170,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});

        _flip=Ui.Button("显示释义 (空格)",(_,_)=>Reveal());
        var bar=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
        bar.Children.Add(_flip);
        bar.Children.Add(Ui.Button("认识 (→)",(_,_)=>Answer(true)));
        bar.Children.Add(Ui.Button("不认识 (←)",(_,_)=>Answer(false)));
        panel.Children.Add(bar);
        Content=panel;

        KeyDown+=(_,e)=>
        {
            if(e.Key==Key.Space){Reveal();e.Handled=true;}
            else if(e.Key==Key.Right){Answer(true);e.Handled=true;}
            else if(e.Key==Key.Left){Answer(false);e.Handled=true;}
            else if(e.Key==Key.Escape)Close();
        };
        Show(0);
    }

    private void Show(int index)
    {
        _index=index;_revealed=false;
        if(_index>=_items.Count)
        {
            _word.Text="完成";_phonetic.Text="";
            _back.Text=$"这一轮 {_items.Count} 个生词，认识 {_known} 个。";
            _back.Visibility=Visibility.Visible;_flip.IsEnabled=false;_progress.Text="";
            return;
        }
        var item=_items[_index];
        _word.Text=item.Word;_phonetic.Text=item.Phonetic;
        _back.Text=string.Join("\n\n",new[]{item.Meaning,item.Context,item.Notes}.Where(x=>x.Length>0));
        _back.Visibility=Visibility.Collapsed;_flip.IsEnabled=true;
        _progress.Text=$"{_index+1} / {_items.Count} · 熟练度 {new string('★',item.Familiarity)}{new string('☆',5-item.Familiarity)}";
    }

    private void Reveal(){if(_index<_items.Count){_revealed=true;_back.Visibility=Visibility.Visible;}}

    private void Answer(bool remembered)
    {
        if(_index>=_items.Count)return;
        if(!_revealed){Reveal();return;}
        _db.RecordReview(_items[_index].Id,remembered);
        if(remembered)_known++;
        Show(_index+1);
    }
}

internal sealed class ClipboardWindow : Window
{
    private readonly LocalDatabase _db;private readonly ClipboardHistoryService _service;
    private readonly DataGrid _grid=new(){AutoGenerateColumns=false,IsReadOnly=true,RowHeight=64,EnableRowVirtualization=true,EnableColumnVirtualization=true};
    private readonly TextBox _search=new();private readonly TextBlock _status=Ui.Text("正在加载历史记录…",12);
    private readonly TextBlock _saveStatus=Ui.Text("",12);
    private readonly DispatcherTimer _historyTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    private readonly StackPanel _historyActions=new(){Orientation=Orientation.Horizontal};
    private readonly Button _pasteButton,_favoriteButton,_deleteButton;
    private bool _historyDirty,_favoritesOnly,_pasting,_mutating;
    private readonly Func<string,int,IReadOnlyList<ClipboardEntrySummary>> _searchHistory;
    private readonly Func<IntPtr,Task> _pasteToTarget;
    private readonly Action<string> _showWarning;
    private readonly CancellationTokenSource _lifetime=new();private CancellationTokenSource? _refresh;
    private readonly IntPtr _returnTo;private int _refreshGeneration;private bool _initialLoadStarted;
    public ClipboardWindow(LocalDatabase db,ClipboardHistoryService service,IntPtr returnTo,
        Func<string,int,IReadOnlyList<ClipboardEntrySummary>>? searchHistory=null,
        Func<IntPtr,Task>? pasteToTarget=null,Action<string>? showWarning=null)
    {
        _db=db;_service=service;_returnTo=returnTo;_searchHistory=searchHistory??db.SearchClipboardSummaries;
        _pasteToTarget=pasteToTarget??PasteToTargetAsync;_showWarning=showWarning??(text=>new ToastWindow(text).Show());
        Title="Gtools · 历史剪贴板";Width=850;MinWidth=600;Height=520;WindowStartupLocation=WindowStartupLocation.CenterScreen;Topmost=true;BuildColumns();
        VirtualizingPanel.SetIsVirtualizing(_grid,true);VirtualizingPanel.SetVirtualizationMode(_grid,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(_grid,true);
        _pasteButton=Ui.Button("粘贴",async(_,_)=>await Paste());
        _favoriteButton=Ui.Button("加入常用",async(_,_)=>await Favorite());
        _deleteButton=Ui.Button("删除",async(_,_)=>await Delete());

        var root=new DockPanel{Margin=new Thickness(8)};
        var toolbar=BuildToolbar();
        DockPanel.SetDock(toolbar,Dock.Top);
        root.Children.Add(toolbar);
        _status.Foreground=Brushes.DimGray;var statusPanel=new StackPanel();statusPanel.Children.Add(_status);statusPanel.Children.Add(_saveStatus);DockPanel.SetDock(statusPanel,Dock.Bottom);root.Children.Add(statusPanel);
        _grid.LoadingRow+=(_,e)=>{if(e.Row.Item is ClipboardViewRow row)_=row.EnsureThumbnailAsync(_db,_lifetime.Token);};
        _grid.MouseDoubleClick+=async(_,_)=>await Paste();_grid.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Paste();}};root.Children.Add(_grid);Content=root;
        _search.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Down&&_grid.Items.Count>0){_grid.SelectedIndex=Math.Max(0,_grid.SelectedIndex);_grid.Focus();_grid.ScrollIntoView(_grid.SelectedItem);e.Handled=true;}};
        KeyDown+=(_,e)=>{if(e.Key==Key.Escape)Close();};Loaded+=(_,_)=>_search.Focus();
        // ContentRendered runs only after WPF has painted the toolbar, headers and loading text. The
        // database query therefore cannot produce the empty white client area seen in older builds.
        ContentRendered+=(_,_)=>{if(_initialLoadStarted)return;_initialLoadStarted=true;_=QueueRefresh(0);};
        _historyTimer.Tick+=(_,_)=>{_historyTimer.Stop();if(_refresh is not null||!_initialLoadStarted)return;_historyDirty=false;_=QueueRefresh(0);};
        _grid.SelectionChanged+=(_,_)=>UpdateSelectionActions();
        UpdateSelectionActions();
        _service.Updated+=OnUpdated;_service.StateChanged+=OnSaveStateChanged;ShowSaveState();
        Closed+=(_,_)=>{_service.Updated-=OnUpdated;_service.StateChanged-=OnSaveStateChanged;_historyTimer.Stop();_refresh?.Cancel();_lifetime.Cancel();};
    }

    private DockPanel BuildToolbar()
    {
        var toolbar=new DockPanel{Margin=new Thickness(0,0,0,4)};
        var views=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var history=new RadioButton{Content="全部历史",IsChecked=true,Margin=new Thickness(0,0,8,0)};
        var favorites=new RadioButton{Content="★ 常用内容",Margin=new Thickness(0,0,8,0)};
        history.Checked+=(_,_)=>SwitchView(favoritesOnly:false);
        favorites.Checked+=(_,_)=>SwitchView(favoritesOnly:true);
        views.Children.Add(history);
        views.Children.Add(favorites);
        DockPanel.SetDock(views,Dock.Left);
        toolbar.Children.Add(views);

        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        var clear=Ui.Button("清空未收藏",async(_,_)=>await MutateAsync(_db.ClearClipboard,"正在清理未收藏记录…"));
        var pause=Ui.Button(_service.Paused?"继续记录":"暂停记录",(sender,_)=>
        {
            _service.Paused=!_service.Paused;
            ((Button)sender).Content=_service.Paused?"继续记录":"暂停记录";
        });
        _historyActions.Children.Add(_deleteButton);
        _historyActions.Children.Add(clear);
        foreach(var button in new[]{_pasteButton,_favoriteButton,_deleteButton,clear,pause})
        {
            button.Padding=new Thickness(6,4,6,4);
            button.Margin=new Thickness(4,0,0,0);
        }
        actions.Children.Add(_pasteButton);
        actions.Children.Add(_favoriteButton);
        actions.Children.Add(_historyActions);
        actions.Children.Add(pause);
        DockPanel.SetDock(actions,Dock.Right);
        toolbar.Children.Add(actions);

        SetSearchLabel();
        _search.VerticalContentAlignment=VerticalAlignment.Center;
        _search.TextChanged+=(_,_)=>_=QueueRefresh(180);
        toolbar.Children.Add(_search);
        return toolbar;
    }

    private void SwitchView(bool favoritesOnly)
    {
        if(_favoritesOnly==favoritesOnly)return;
        _favoritesOnly=favoritesOnly;
        _grid.ItemsSource=null;
        FindHistoryScroll(_grid)?.ScrollToTop();
        _historyActions.Visibility=favoritesOnly?Visibility.Collapsed:Visibility.Visible;
        SetSearchLabel();
        _search.Clear();
        UpdateSelectionActions();
        _=QueueRefresh(0);
    }

    private string ViewName=>_favoritesOnly?"常用内容":"历史记录";

    private void SetSearchLabel()
    {
        var label=$"搜索{ViewName}";
        _search.ToolTip=label;
        System.Windows.Automation.AutomationProperties.SetName(_search,label);
    }

    private void UpdateSelectionActions()
    {
        var selected=_grid.SelectedItem as ClipboardViewRow;
        var canAct=!_pasting&&!_mutating;
        _pasteButton.IsEnabled=canAct&&selected is not null;
        _favoriteButton.IsEnabled=_pasteButton.IsEnabled;
        _deleteButton.IsEnabled=_pasteButton.IsEnabled;
        _historyActions.IsEnabled=canAct;
        var removing=selected?.IsFavorite==true||_favoritesOnly;
        _favoriteButton.Content=removing?"移出常用":"加入常用";
        _favoriteButton.ToolTip=removing?"取消收藏，并保留原历史记录。":"收藏到常用内容，并保护记录免于自动清理。";
    }
    internal void FocusSearch(){Activate();_search.Focus();_search.SelectAll();}
    internal string StatusText=>_status.Text;internal int VisibleRowCount=>_grid.Items.Count;
    internal string SaveStatusText=>_saveStatus.Text;
    private void OnSaveStateChanged(object? sender,EventArgs e)
    {
        if(!_lifetime.IsCancellationRequested)_=Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(!_lifetime.IsCancellationRequested)ShowSaveState();}));
    }
    private void ShowSaveState(){var state=_service.State;_saveStatus.Text=state.Message;_saveStatus.Foreground=state.LastError is not null?Brushes.Firebrick:state.PendingCount>0?Brushes.DarkSlateBlue:Brushes.DimGray;}
    private void OnUpdated(object? s,EventArgs e)
    {
        if(_lifetime.IsCancellationRequested)return;
        _=Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(_lifetime.IsCancellationRequested)return;_historyDirty=true;if(!_historyTimer.IsEnabled)_historyTimer.Start();}));
    }
    private void BuildColumns()
    {
        _grid.Columns.Add(new DataGridTextColumn{Header="★",Binding=new System.Windows.Data.Binding(nameof(ClipboardViewRow.Favorite)),Width=36});
        var imageFactory=new FrameworkElementFactory(typeof(Image));imageFactory.SetBinding(Image.SourceProperty,new System.Windows.Data.Binding(nameof(ClipboardViewRow.Thumbnail)));imageFactory.SetValue(Image.StretchProperty,Stretch.Uniform);var template=new DataTemplate{VisualTree=imageFactory};_grid.Columns.Add(new DataGridTemplateColumn{Header="预览",CellTemplate=template,Width=100});
        _grid.Columns.Add(new DataGridTextColumn{Header="内容",Binding=new System.Windows.Data.Binding(nameof(ClipboardViewRow.Preview)),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});_grid.Columns.Add(new DataGridTextColumn{Header="类型",Binding=new System.Windows.Data.Binding(nameof(ClipboardViewRow.Kind)),Width=80});_grid.Columns.Add(new DataGridTextColumn{Header="时间",Binding=new System.Windows.Data.Binding(nameof(ClipboardViewRow.Time)),Width=145});
    }
    private Task QueueRefresh(int delayMilliseconds)
    {
        if(_lifetime.IsCancellationRequested)return Task.CompletedTask;
        _refresh?.Cancel();var cts=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);_refresh=cts;
        var generation=++_refreshGeneration;
        if(_grid.ItemsSource is null)
        {
            _status.Text=$"正在加载{ViewName}…";
            _status.Foreground=Brushes.DimGray;
        }
        return RefreshAsync(_search.Text,_favoritesOnly,delayMilliseconds,generation,cts);
    }
    private async Task RefreshAsync(string query,bool favoritesOnly,int delayMilliseconds,int generation,CancellationTokenSource owner)
    {
        try
        {
            if(delayMilliseconds>0)await Task.Delay(delayMilliseconds,owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            if(_grid.ItemsSource is not null)_status.Text=$"正在更新{ViewName}…";
            var summaries=await Task.Run(()=>favoritesOnly?_db.SearchFavoriteClipboardSummaries(query):_searchHistory(query,100),owner.Token);
            owner.Token.ThrowIfCancellationRequested();if(generation!=_refreshGeneration)return;
            // Capture the latest selection/viewport after the query; the user may have scrolled meanwhile.
            var selectedId=(_grid.SelectedItem as ClipboardViewRow)?.Id;
            var previousRows=_grid.Items.OfType<ClipboardViewRow>().ToArray();
            var existing=previousRows.ToDictionary(x=>x.Id);
            var rows=summaries.Select(x=>existing.TryGetValue(x.Id,out var row)&&row.Matches(x)?row:new ClipboardViewRow(x)).ToArray();
            if(_grid.ItemsSource is null||!previousRows.SequenceEqual(rows))
            {
                var scroll=FindHistoryScroll(_grid);
                var scrollOffset=previousRows.Length==0?0:scroll?.VerticalOffset??0;
                var anchorIndex=(int)Math.Floor(scrollOffset);
                var anchorId=anchorIndex<previousRows.Length?previousRows[anchorIndex].Id:(long?)null;
                _grid.ItemsSource=rows;
                _grid.SelectedItem=selectedId is long id?rows.FirstOrDefault(x=>x.Id==id):null;
                var index=anchorId is long anchor?Array.FindIndex(rows,x=>x.Id==anchor):-1;
                scroll?.ScrollToVerticalOffset(scrollOffset>0&&index>=0?index+scrollOffset-anchorIndex:scrollOffset);
            }
            Title=$"Gtools · 历史剪贴板 · {_db.DatabaseSizeBytes/1024d/1024:0.0} MB";
            _status.Text=rows.Length>0
                ?$"显示 {rows.Length} 条 · 最近复制或使用优先 · 图片缩略图按需加载"
                :!string.IsNullOrWhiteSpace(query)?$"没有匹配的{ViewName}。"
                :favoritesOnly?"还没有常用内容。在「全部历史」选择记录，再点击「加入常用」。":"还没有剪贴板记录。";
            _status.Foreground=Brushes.DimGray;
            var savedAt=_service.State.LastSavedAt;if(savedAt>0)DiagnosticLog.Write("clipboard","history.updated","历史面板已更新",data:new Dictionary<string,object?>{{"rows",rows.Length},{"sinceSavedMs",Stopwatch.GetElapsedTime(savedAt).TotalMilliseconds}});
        }
        catch(OperationCanceledException) when(owner.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(!owner.IsCancellationRequested&&generation==_refreshGeneration){_grid.ItemsSource=Array.Empty<ClipboardViewRow>();_status.Text="加载失败："+ex.Message;_status.Foreground=Brushes.Firebrick;DiagnosticLog.Write("clipboard","history.load.failed",ex.Message,"Error");}
        }
        finally{if(ReferenceEquals(_refresh,owner)){_refresh=null;if(_historyDirty&&!_lifetime.IsCancellationRequested&&!_historyTimer.IsEnabled)_historyTimer.Start();}owner.Dispose();}
    }
    private static ScrollViewer? FindHistoryScroll(DependencyObject root)
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is ScrollViewer scroll)return scroll;var nested=FindHistoryScroll(child);if(nested is not null)return nested;}return null;
    }
    private async Task Paste()
    {
        if(_pasting||_mutating||_grid.SelectedItem is not ClipboardViewRow row)return;
        _pasting=true;UpdateSelectionActions();
        try
        {
            _status.Text="正在恢复所选内容…";var entry=await Task.Run(()=>_db.GetClipboard(row.Id),_lifetime.Token);
            if(entry is null){await QueueRefresh(0);return;}
            var result=await _service.RestoreAsync(entry);Close();
            try{await _pasteToTarget(_returnTo);}
            finally{if(result.Warning is not null)_showWarning(result.Warning);}
        }
        catch(OperationCanceledException) when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){_status.Text="恢复失败："+ex.Message;_status.Foreground=Brushes.Firebrick;if(!IsVisible)_showWarning(_status.Text);DiagnosticLog.Write("clipboard","history.restore.failed",ex.Message,"Error");}
        finally{_pasting=false;if(!_lifetime.IsCancellationRequested)UpdateSelectionActions();}
    }
    private static async Task PasteToTargetAsync(IntPtr target)
    {
        await Task.Delay(100);NativeMethods.ShowWindow(target,NativeMethods.SW_RESTORE);
        NativeMethods.SetForegroundWindow(target);await Task.Delay(80);NativeMethods.Paste();
    }
    private async Task Favorite(){if(_grid.SelectedItem is ClipboardViewRow row)await MutateAsync(()=>_db.SetClipboardFavorite(row.Id,!row.IsFavorite),"正在更新收藏…");}
    private async Task Delete(){if(_grid.SelectedItem is ClipboardViewRow row)await MutateAsync(()=>_db.DeleteClipboard(row.Id),"正在删除…");}
    private async Task MutateAsync(Action mutation,string status)
    {
        if(_mutating||_pasting)return;
        _mutating=true;UpdateSelectionActions();
        try{_status.Text=status;await Task.Run(mutation,_lifetime.Token);await QueueRefresh(0);}
        catch(OperationCanceledException) when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){_status.Text="操作失败："+ex.Message;_status.Foreground=Brushes.Firebrick;DiagnosticLog.Write("clipboard","history.mutate.failed",ex.Message,"Error");}
        finally{_mutating=false;if(!_lifetime.IsCancellationRequested)UpdateSelectionActions();}
    }
}

internal sealed class ClipboardViewRow : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly SemaphoreSlim ThumbnailGate=new(2,2);
    private readonly ClipboardEntrySummary _entry;private BitmapSource? _thumbnail;private int _thumbnailState;
    public ClipboardViewRow(ClipboardEntrySummary entry){_entry=entry;}
    internal bool Matches(ClipboardEntrySummary entry)=>_entry==entry;
    public long Id=>_entry.Id;public bool IsFavorite=>_entry.IsFavorite;public string Favorite=>IsFavorite?"★":"";
    public string Preview=>_entry.Preview;public string Kind=>_entry.Kind;public string Time=>_entry.CreatedAt.LocalDateTime.ToString("MM-dd HH:mm");
    public BitmapSource? Thumbnail{get=>_thumbnail;private set{_thumbnail=value;PropertyChanged?.Invoke(this,new(nameof(Thumbnail)));}}
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public async Task EnsureThumbnailAsync(LocalDatabase db,CancellationToken token)
    {
        if(!_entry.HasImage||Interlocked.CompareExchange(ref _thumbnailState,1,0)!=0)return;
        try
        {
            await ThumbnailGate.WaitAsync(token);
            try
            {
                var image=await Task.Run(()=>DecodeThumbnail(db.GetClipboardImage(Id)),token);token.ThrowIfCancellationRequested();Thumbnail=image;
            }
            finally{ThumbnailGate.Release();}
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex){DiagnosticLog.Write("clipboard","thumbnail.load.failed",ex.Message,"Warning",data:new Dictionary<string,object?>{{"entryId",Id}});}
        finally{if(_thumbnail is null)Interlocked.Exchange(ref _thumbnailState,0);}
    }

    internal static BitmapSource? DecodeThumbnail(byte[]? png,int decodePixelWidth=96)
    {
        if(png is null||png.Length==0)return null;
        using var ms=new MemoryStream(png);var image=new BitmapImage();image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
        image.DecodePixelWidth=Math.Clamp(decodePixelWidth,32,512);image.StreamSource=ms;image.EndInit();image.Freeze();return image;
    }
}

/// <summary>
/// 右下角的悬浮窗，承载两块可以各自独立显隐的内容：上面是待办清单，下面是性能悬浮条。
/// 做成一个窗口而不是两个互相跟随的窗口，是为了避开同步移动、z-order 和多显示器 DPI 那一堆麻烦。
///
/// 位置约定：设置里存的锚点是<b>最下面那一块的左上角</b>。待办块展开时窗口向上生长，
/// 下面的流量条必须原地不动，见 <see cref="FloatingDockLayout"/>。
/// </summary>
internal sealed partial class FloatingDockWindow : Window
{
    // 折叠宽度比原来的 170 多出 18px，正好补上折叠箭头占掉的那一列；
    // 否则速率会被截成「25.4 KB/」这种样子。两列指标的可用宽度和加箭头之前一致。
    private const double CollapsedWidth=188,ExpandedWidth=262,BlockGap=4;
    private const double TodoToolsToggleHeight=21;

    private readonly TextBlock _up=new(),_down=new(),_cpu=new(),_ram=new();
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private readonly SystemMetrics _metrics=new();
    private readonly GtoolsSettings _settings;private readonly SettingsStore _store;private readonly LocalDatabase _db;
    private readonly StackPanel _root=new();
    private readonly Border _monitorBlock,_todoBlock;
    private readonly StackPanel _todoRows=new();
    private readonly ScrollViewer _todoScroll;
    private readonly TextBox _todoInput=new();
    private readonly TextBlock _todoCount=Ui.Text("",11);
    private readonly TextBlock _todoCalendar=Ui.Text("",11);
    private readonly DispatcherTimer _calendarTimer=new(){Interval=TimeSpan.FromSeconds(30)};
    private readonly TodoCalendarState _calendar;
    private string _todoCountText="",_todoCountTip="";
    private bool _calendarEventsAttached,_calendarDisposed;
    private readonly TodoUndoHistory _undo;
    private Button _undoButton=null!;
    private readonly Popup _todoColorPopup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom};
    // 行操作默认收起：悬停露出加粗/更多/删除，「更多」再展开编辑与样式。两种状态都按事项 Id 记，
    // 上移、置顶、勾选导致整表重建后，展开的工具栏和编辑中的输入框仍跟着同一条事项。
    private long? _todoToolsId,_todoEditingId;
    private readonly Dictionary<long,TodoRowView> _todoRowViews=new();
    private sealed record TodoRowView(Grid Row,TextBlock? Text,StackPanel Actions,Button More,
        StackPanel Tools,Button Bold,Button Italic)
    {
        public bool Hovered { get; set; }
    }
    private string? _todoEditDraft;
    private TextBox? _todoEditor;
    // 删除/清除/撤销后，在计数位置短暂提示一句，让人知道「可以撤销」。
    private readonly DispatcherTimer _noticeTimer=new(){Interval=TimeSpan.FromSeconds(5)};
    private string? _notice;
    private readonly Button _chevron;
    private readonly DockTheme _theme;
    private readonly DesktopLayerHost _desktopLayer;
    private bool _monitorVisible,_todoEnabled,_repositionQueued;
    private bool _dragging;
    private System.Drawing.Point _dragCursor;
    private double _dragWindowLeft,_dragWindowTop;

    // 每天重复的事项在这一天已经按日期复位过了，同一天里不再重复读写数据库。
    private readonly Func<DateTime> _today;
    private DateTime? _dailyResetDay;

    public FloatingDockWindow(GtoolsSettings settings,SettingsStore store,LocalDatabase db,Func<DateTime>? today=null)
    {
        _settings=settings;_store=store;_db=db;_theme=DockTheme.For(settings.MonitorTheme);
        _today=today??(()=>DateTime.Today);
        _calendar=new TodoCalendarState(_today);
        _undo=new TodoUndoHistory(db);
        _noticeTimer.Tick+=(_,_)=>ClearTodoNotice();
        _calendarTimer.Tick+=(_,_)=>RefreshTodoCalendar();
        Title="Gtools 悬浮条";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;SizeToContent=SizeToContent.Height;
        ShowInTaskbar=false;Topmost=false;ShowActivated=false;AllowsTransparency=true;Background=Brushes.Transparent;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Width=CollapsedWidth;

        _desktopLayer=new DesktopLayerHost(this);
        _desktopLayer.PlacementInvalidated+=(_,_)=>ScheduleReposition();

        _todoScroll=new ScrollViewer{Content=_todoRows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        WireTodoDrag();
        _todoBlock=BuildTodoBlock();
        (_monitorBlock,_chevron)=BuildMonitorBlock();
        _root.Children.Add(_todoBlock);_root.Children.Add(_monitorBlock);
        Content=_root;

        _todoBlock.Visibility=Visibility.Collapsed;_monitorBlock.Visibility=Visibility.Collapsed;

        SourceInitialized+=(_,_)=>_desktopLayer.Initialize();
        Loaded+=(_,_)=>
        {
            AttachCalendarEvents();SetCalendarVisible(IsVisible&&TodoVisible);
            // 第一遍尽快恢复位置；第二遍等 SizeToContent 和桌面 owner 都稳定后再校正。
            // Windows 11 上透明 owned popup 的最终 HWND 坐标可能晚于 Loaded 才确定。
            Reposition();
            Dispatcher.BeginInvoke(() =>
            {
                _desktopLayer.ReassertDesktopLayer();
                Reposition();
            },DispatcherPriority.ContextIdle);
        };
        Activated+=(_,_)=>Dispatcher.BeginInvoke(() =>
        {
            _desktopLayer.ReassertDesktopLayer();
            Reposition();
        },DispatcherPriority.ContextIdle);
        IsVisibleChanged+=(_,_)=>
        {
            SetCalendarVisible(IsVisible&&TodoVisible);
            if(!IsVisible){_todoColorPopup.IsOpen=false;return;}
            if(!IsLoaded)return;
            _desktopLayer.EnsureAttached();
            ScheduleReposition();
        };
        SizeChanged+=(_,_)=>ScheduleReposition();
        _timer.Tick+=(_,_)=>
        {
            var s=_metrics.Sample();
            _up.Text=SystemSnapshot.Rate(s.UpBytes);_down.Text=SystemSnapshot.Rate(s.DownBytes);
            _cpu.Text=$"{s.Cpu:0} %";_ram.Text=$"{s.Memory:0} %";
        };
        Closed+=async(_,_)=>{SavePendingTodoEdit();DisposeTodoCalendar();_todoColorPopup.IsOpen=false;_desktopLayer.Dispose();await _store.SaveAsync();};
    }

    // ---------- 模块开关 ----------

    public void ShowMonitor(bool visible)
    {
        _monitorVisible=visible;
        _monitorBlock.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        if(visible)_timer.Start();else _timer.Stop();
        Sync();
    }

    public void ShowTodo(bool enabled)
    {
        _todoEnabled=enabled;
        if(enabled)RefreshTodo();
        Sync();
    }

    private bool TodoVisible=>_todoEnabled&&_settings.TodoExpanded;

    private void Sync()
    {
        _todoBlock.Visibility=TodoVisible?Visibility.Visible:Visibility.Collapsed;
        _todoBlock.Margin=TodoVisible?new Thickness(0,0,0,BlockGap):new Thickness(0);
        _chevron.Visibility=_todoEnabled&&_monitorVisible?Visibility.Visible:Visibility.Collapsed;
        UpdateChevron();
        Width=TodoVisible?ExpandedWidth:CollapsedWidth;
        if(_monitorVisible||TodoVisible)
        {
            if(!IsVisible)Show();
            ScheduleReposition();
        }
        else if(IsVisible)Hide();
        SetCalendarVisible(IsVisible&&TodoVisible);
    }

    // Calendar refresh is independent of the performance sampler and reloads rows only when a new day
    // actually restores daily todos; otherwise rows, scroll and an in-progress edit stay untouched.
    private void SetCalendarVisible(bool visible)
    {
        if(_calendarDisposed)return;
        if(visible){RefreshTodoCalendar();_calendarTimer.Start();}
        else _calendarTimer.Stop();
    }

    private void RefreshTodoCalendar()
    {
        if(_calendarDisposed||!_calendar.Refresh())return;
        _todoCalendar.Text=_calendar.Current!.Text;_todoCalendar.ToolTip=_calendar.Current.ToolTip;
        // 浮窗一直开着跨过了零点：只有真的恢复了每日事项才重建列表，否则行、滚动位置和编辑状态都不动。
        if(ResetDailyTodosForToday())RefreshTodoKeepingScroll();
    }

    private void AttachCalendarEvents()
    {
        if(_calendarEventsAttached||_calendarDisposed)return;
        SystemEvents.TimeChanged+=CalendarTimeChanged;
        SystemEvents.PowerModeChanged+=CalendarPowerModeChanged;
        _calendarEventsAttached=true;
    }

    private void CalendarTimeChanged(object? sender,EventArgs e)=>QueueCalendarRefresh();
    private void CalendarPowerModeChanged(object sender,PowerModeChangedEventArgs e)
    {
        if(e.Mode==PowerModes.Resume)QueueCalendarRefresh();
    }

    private void QueueCalendarRefresh()
    {
        if(_calendarDisposed||Dispatcher.HasShutdownStarted||Dispatcher.HasShutdownFinished)return;
        Dispatcher.BeginInvoke(()=>{if(!_calendarDisposed&&_calendarTimer.IsEnabled)RefreshTodoCalendar();});
    }

    private void DisposeTodoCalendar()
    {
        _calendarDisposed=true;_calendarTimer.Stop();
        if(!_calendarEventsAttached)return;
        SystemEvents.TimeChanged-=CalendarTimeChanged;
        SystemEvents.PowerModeChanged-=CalendarPowerModeChanged;
        _calendarEventsAttached=false;
    }

    /// <summary>折叠状态下把未完成条数显示在箭头上，正好服务“容易忘”这个诉求。</summary>
    private void UpdateChevron()
    {
        if(TodoVisible){_chevron.Content="▾";return;}
        if(_todoEnabled)ResetDailyTodosForToday();
        var pending=_todoEnabled?_db.ListTodo().Count(x=>!x.IsDone):0;
        _chevron.Content=pending>0?$"▴{pending}":"▴";
    }

    private void ToggleTodo()
    {
        _settings.TodoExpanded=!_settings.TodoExpanded;
        if(!_settings.TodoExpanded){SavePendingTodoEdit();_todoToolsId=null;}
        if(_settings.TodoExpanded)RefreshTodo();
        Sync();
        _=_store.SaveAsync();
    }

    // ---------- 位置 ----------

    private double AboveHeight=>TodoVisible?_todoBlock.ActualHeight+BlockGap:0;

    private void ScheduleReposition()
    {
        if(!IsLoaded||_repositionQueued)return;
        _repositionQueued=true;
        Dispatcher.BeginInvoke(() =>
        {
            _repositionQueued=false;
            Reposition();
        },DispatcherPriority.Loaded);
    }

    // 自动布局只能读取锚点，不能回写。位置只在用户拖动完成后保存；否则启动时
    // Explorer 的瞬时 (0,0) 或 SizeToContent 的中间尺寸会污染原本正确的右下角坐标。
    private void Reposition()
    {
        if(!IsLoaded)return;
        _desktopLayer.EnsureAttached();
        var work=SystemParameters.WorkArea;
        var (left,top)=FloatingDockLayout.Resolve(_settings.MonitorLeft,_settings.MonitorTop,AboveHeight,
            ActualWidth>0?ActualWidth:Width,ActualHeight>0?ActualHeight:Height,
            new DesktopRect((int)work.Left,(int)work.Top,(int)work.Right,(int)work.Bottom));
        _desktopLayer.MoveToScreenDip(left,top);
    }

    private void SaveAnchor()
    {
        var position=_desktopLayer.GetScreenDipPosition();
        var (left,top)=FloatingDockLayout.AnchorOf(position.Left,position.Top,AboveHeight);
        _settings.MonitorLeft=left;_settings.MonitorTop=top;
    }

    /// <summary>只有拖拽区能拖窗口。挂在整个窗口上会把复选框和输入框的点击全抢走。</summary>
    private void EnableDrag(UIElement handle)
    {
        handle.MouseLeftButtonDown+=(_,e)=>
        {
            if(_settings.MonitorLocked||e.ButtonState!=MouseButtonState.Pressed)return;
            if(e.OriginalSource is Control)return; // 按钮、复选框、输入框上的点击不算拖拽
            if(!NativeMethods.GetCursorPos(out _dragCursor))return;
            var position=_desktopLayer.GetScreenDipPosition();
            _dragWindowLeft=position.Left;_dragWindowTop=position.Top;_dragging=true;
            handle.CaptureMouse();e.Handled=true;
        };
        handle.MouseMove+=(_,e)=>
        {
            if(!_dragging||e.LeftButton!=MouseButtonState.Pressed)return;
            if(!NativeMethods.GetCursorPos(out var cursor))return;
            var delta=_desktopLayer.PixelDeltaToDip(cursor.X-_dragCursor.X,cursor.Y-_dragCursor.Y);
            _desktopLayer.MoveToScreenDip(_dragWindowLeft+delta.X,_dragWindowTop+delta.Y);
            e.Handled=true;
        };
        handle.MouseLeftButtonUp+=(_,e)=>FinishDrag(handle,e);
        handle.LostMouseCapture+=(_,_)=>{if(_dragging){_dragging=false;SaveAnchor();Reposition();}};
    }

    private void FinishDrag(UIElement handle,MouseButtonEventArgs e)
    {
        if(!_dragging)return;
        _dragging=false;handle.ReleaseMouseCapture();SaveAnchor();Reposition();_=_store.SaveAsync();e.Handled=true;
    }

    // ---------- 待办块 ----------

    private Border BuildTodoBlock()
    {
        var panel=new StackPanel{Margin=new Thickness(7,5,7,6)};

        var header=new Grid();
        header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        header.ColumnDefinitions.Add(new());
        header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var title=Ui.Text("待办",11.5,FontWeights.SemiBold);title.Foreground=_theme.Foreground;title.Margin=new Thickness(1,0,4,0);
        Grid.SetColumn(title,0);header.Children.Add(title);
        _todoCount.Foreground=_theme.Muted;_todoCount.Margin=new Thickness(0,0,4,0);_todoCount.VerticalAlignment=VerticalAlignment.Center;
        _todoCount.TextWrapping=TextWrapping.NoWrap;_todoCount.TextTrimming=TextTrimming.CharacterEllipsis;
        ToolTipService.SetPlacement(_todoCount,PlacementMode.Top);
        Grid.SetColumn(_todoCount,1);header.Children.Add(_todoCount);
        _todoCalendar.Foreground=_theme.Muted;_todoCalendar.Margin=new Thickness(0,0,6,0);
        _todoCalendar.TextWrapping=TextWrapping.NoWrap;_todoCalendar.VerticalAlignment=VerticalAlignment.Center;
        _todoCalendar.FlowDirection=FlowDirection.LeftToRight;
        ToolTipService.SetPlacement(_todoCalendar,PlacementMode.Top);
        Grid.SetColumn(_todoCalendar,2);header.Children.Add(_todoCalendar);
        _undoButton=IconButton("撤销","↶",(_,_)=>UndoTodo());
        // 刚删完东西的时候要一眼找得到：比旁边的灰色小图标大一号，用主题色。
        _undoButton.FontSize=14;_undoButton.Width=20;_undoButton.Foreground=_theme.Foreground;_undoButton.FontWeight=FontWeights.Bold;
        _undoButton.Visibility=Visibility.Collapsed;
        var clear=IconButton("清除已完成","⌫",(_,_)=>ClearCompletedTodo());
        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        actions.Children.Add(_undoButton);actions.Children.Add(clear);
        Grid.SetColumn(actions,3);header.Children.Add(actions);
        panel.Children.Add(header);
        EnableDrag(header);

        _todoInput.FontSize=11.5;_todoInput.Margin=new Thickness(1,4,1,4);_todoInput.Padding=new Thickness(4,2,4,2);
        _todoInput.Background=_theme.InputBackground;_todoInput.Foreground=_theme.Foreground;
        _todoInput.BorderBrush=_theme.Border;_todoInput.BorderThickness=new Thickness(1);
        _todoInput.ToolTip="输入后按回车添加";
        ToolTipService.SetPlacement(_todoInput,PlacementMode.Top);
        _todoInput.KeyDown+=(_,e)=>
        {
            if(e.Key==Key.Enter){AddTodo();e.Handled=true;}
            else if(e.Key==Key.Escape){_todoInput.Clear();e.Handled=true;}
        };
        // ShowActivated=false 的置顶窗口不会自动接管键盘焦点，点输入框时要显式激活。
        _todoInput.PreviewMouseLeftButtonDown+=(_,_)=>{Activate();_todoInput.Focus();};
        panel.Children.Add(BuildTodoEntry());

        var list=new Grid();list.Children.Add(_todoScroll);list.Children.Add(_todoDragOverlay);
        panel.Children.Add(list);
        return new Border
        {
            Background=_theme.Background,BorderBrush=_theme.Border,BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(3),Child=panel
        };
    }

    private void AddTodo()
    {
        var text=_todoInput.Text.Trim();
        if(text.Length==0)return;
        try
        {
            var id=_db.AddTodo(text,_newTodoColor);
            RememberAddedTodoColor();
            OpenTodoGroupForItem(_newTodoColor);
            _todoInput.Clear();
            RefreshTodoKeepingScroll();BringTodoIntoView(id);
        }
        catch(Exception ex){DiagnosticLog.Write("todo","add.failed",ex.GetType().Name,"Error");ShowTodoNotice("添加待办失败，请重试");}
    }

    private void DeleteTodo(TodoItem item)
    {
        if(_undo.Delete(item.Id) is not null)ShowTodoNotice("已删除，可撤销");
        RefreshTodo();
    }

    private void ClearCompletedTodo()
    {
        var cleared=_undo.ClearCompleted();
        if(cleared>0)ShowTodoNotice($"已清除 {cleared} 项，可撤销");
        // 只剩每日事项打着勾时，按钮点了没反应会让人以为坏了，说一句原因。
        else if(_db.ListTodo().Any(x=>x.IsDaily&&x.IsDone))ShowTodoNotice("每日事项明天自动恢复，不清除");
        RefreshTodo();
    }

    /// <returns>是否真的有每日事项被恢复（需要重建列表）。</returns>
    private bool ResetDailyTodosForToday()
    {
        var day=_today().Date;
        if(_dailyResetDay==day)return false;
        try{var restored=_db.ResetDailyTodos(day);_dailyResetDay=day;return restored>0;}
        catch(Exception ex){DiagnosticLog.Write("todo","daily.reset.failed",ex.GetType().Name,"Error");return false;}
    }

    private void ToggleTodoDaily(long id)
    {
        try
        {
            var current=_db.ListTodo().FirstOrDefault(x=>x.Id==id);
            if(current is null)return;
            _db.SetTodoDaily(id,!current.IsDaily);
            // 把一条很早以前就勾掉的事项改成每日：今天立刻恢复，而不是等到明天。
            _dailyResetDay=null;
            ShowTodoNotice(current.IsDaily?"已取消每天重复":"已设为每天重复");
            RefreshTodoKeepingScroll();
        }
        catch(Exception ex)
        {
            DiagnosticLog.Write("todo","daily.failed",ex.GetType().Name,"Error");
            ShowTodoNotice("设置失败，请重试");
        }
    }

    private void UndoTodo()
    {
        var step=_undo.Undo();
        if(step is null)return;
        ShowTodoNotice(step.Items.Count==1?"已恢复":$"已恢复 {step.Items.Count} 项");
        RefreshTodo();
    }

    private void ShowTodoNotice(string text)
    {
        _notice=text;_noticeTimer.Stop();_noticeTimer.Start();
        UpdateTodoHeader();
    }

    private void ClearTodoNotice()
    {
        _noticeTimer.Stop();_notice=null;UpdateTodoHeader();RefreshTodoCalendar();
    }

    private void UpdateTodoHeader()
    {
        _todoCount.Text=_notice??_todoCountText;_todoCount.ToolTip=_notice??_todoCountTip;
        _todoCalendar.Visibility=_notice is null?Visibility.Visible:Visibility.Collapsed;
    }

    internal bool EditingTodo => _todoEditingId != null || _todoDragging != null || _todoDragCandidate != null || _todoColorPopup.IsOpen;

    internal void PrepareTodoBackup()
    {
        if (SavePendingTodoEdit()) RefreshTodoKeepingScroll();
    }

    internal void ReloadTodoAfterBackup(bool wholeBoard)
    {
        if (wholeBoard)
        {
            _undo.Clear();
            _todoToolsId = null;
        }
        RefreshTodoKeepingScroll();
    }

    private void RefreshTodo()
    {
        _todoColorPopup.IsOpen=false;
        // 编辑中被别的操作触发重建（勾选、上移等）时，把已输入的草稿带到新行里，焦点也跟过去。
        var editorFocused=_todoEditor?.IsKeyboardFocusWithin==true;
        if(_todoEditingId is not null&&_todoEditor is not null)_todoEditDraft=_todoEditor.Text;
        _todoEditor=null;
        ResetDailyTodosForToday();
        var items=_db.ListTodo();
        InitializeTodoGroups(items);
        _todoDragItems=items;
        if(_todoToolsId is { } tools&&items.All(x=>x.Id!=tools))_todoToolsId=null;
        if(_todoEditingId is { } editing&&items.All(x=>x.Id!=editing)){_todoEditingId=null;_todoEditDraft=null;}
        _todoRowViews.Clear();_todoGroupHeaders.Clear();_todoRows.Children.Clear();
        var collapsed=TodoBoardOrder.CollapsedGroups(_settings.TodoCollapsedColorGroups).ToHashSet();
        var counts=items.Where(x=>!x.IsDone).GroupBy(x=>x.TextColor).ToDictionary(x=>x.Key,x=>x.Count());
        TodoItem? previous=null;
        foreach(var item in TodoBoardOrder.Display(items,_todoGroups))
        {
            var folded=!item.IsDone&&collapsed.Contains(item.TextColor);
            if(!item.IsDone&&item.TextColor!=TodoTextColor.Red&&(previous is null||previous.TextColor!=item.TextColor))
            {
                var header=BuildTodoGroupHeader(item.TextColor,counts[item.TextColor],folded);
                _todoGroupHeaders.Add(item.TextColor,(header,item));
                _todoRows.Children.Add(header);
            }
            if(!folded)_todoRows.Children.Add(TodoRow(item,items,item.IsDone&&previous is {IsDone:false}));
            previous=item;
        }
        if(editorFocused)FocusTodoEditor();
        var pending=items.Count(x=>!x.IsDone);
        _todoCountText=items.Count==0?"":pending>0?$"{pending}项":"全部完成";
        _todoCountTip=items.Count==0?"暂无待办":pending>0?$"{pending} 项未完成":"全部完成";
        UpdateTodoHeader();RefreshTodoCalendar();
        _undoButton.Visibility=_undo.CanUndo?Visibility.Visible:Visibility.Collapsed;
        _undoButton.ToolTip=_undo.CanUndo?$"撤销：{_undo.NextDescription}":null;
        // 超过设定行数就滚动，避免浮窗长到顶天。
        _todoScroll.MaxHeight=Math.Max(1,Math.Clamp(_settings.TodoVisibleRows,1,20))*24;
        UpdateChevron();
    }

    private UIElement TodoRow(TodoItem item,IReadOnlyList<TodoItem> all,bool separate)
    {
        var editing=_todoEditingId==item.Id;
        var toolsOpen=!editing&&_todoToolsId==item.Id;
        // 透明背景让整行（包括文字右侧的空白）都能接到悬停。
        var row=new Grid{Margin=new Thickness(0,1,0,1),Tag=item.Id,Background=toolsOpen?_theme.InputBackground:Brushes.Transparent};
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        // 提前给较高的展开按钮留位，避免悬停时突然撑高这一行。
        row.RowDefinitions.Add(new(){Height=GridLength.Auto,MinHeight=TodoToolsToggleHeight});
        row.RowDefinitions.Add(new(){Height=GridLength.Auto});

        // 勾选框和行内按钮都不抢键盘焦点：编辑某条时去点别的行，编辑框不会先失焦把整表重建掉，导致这一下点空。
        var check=new CheckBox{IsChecked=item.IsDone,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(1,0,4,0),Focusable=false};
        // 用 Checked/Unchecked 而不是 Click：勾选状态还可能被鼠标以外的途径改变（键盘、辅助功能/UI 自动化），
        // 只挂 Click 的话界面打了勾但数据库没写，重启就丢。
        void Toggled(object? _,RoutedEventArgs __){_db.SetTodoDone(item.Id,check.IsChecked==true);RefreshTodoKeepingScroll();}
        check.Checked+=Toggled;check.Unchecked+=Toggled;
        row.Children.Add(check);

        UIElement content;
        if(editing)content=TodoEditor(item);
        else
        {
            var text=new TextBlock
            {
                FontSize=11.5,VerticalAlignment=VerticalAlignment.Center,
                TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=item.Text,
                Foreground=TodoColorBrush(item.TextColor),Opacity=item.IsDone?.65:1,
                FontWeight=item.IsBold?FontWeights.Bold:FontWeights.Normal,
                FontStyle=item.IsItalic?FontStyles.Italic:FontStyles.Normal,
                TextDecorations=item.IsDone?TextDecorations.Strikethrough:null
            };
            // 每日事项加 ↻ 前缀，直接拼进同一段文字：不用内联 Run，否则 TextBlock.Text 和无障碍名称会变成空串。
            text.Text=item.IsDaily?"↻ "+item.Text:item.Text;
            if(item.IsDaily)text.ToolTip=item.Text+(item.IsDone?"\n今天已完成，明天自动恢复":"\n每天重复：勾选后明天自动恢复");
            ToolTipService.SetPlacement(text,PlacementMode.Top);
            text.MouseLeftButtonDown+=(_,e)=>{if(e.ClickCount==2){BeginTodoEdit(item.Id);e.Handled=true;}};
            if(!item.IsDone)
            {
                text.Cursor=Cursors.SizeNS;
                text.PreviewMouseLeftButtonDown+=(_,e)=>StartTodoDragCandidate(item,e);
            }
            content=text;
        }
        Grid.SetColumn(content,1);row.Children.Add(content);

        // 常用的三个：平时隐藏，悬停才出现；工具栏展开时常驻，方便再点「更多」收起。
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(3,0,0,0),
            Visibility=toolsOpen?Visibility.Visible:Visibility.Collapsed};
        var bold=TodoStyleButton("加粗","B",item.IsBold,()=>ChangeTodoStyle(item.Id,x=>x with{IsBold=!x.IsBold}));
        bold.FontWeight=FontWeights.Bold;actions.Children.Add(bold);
        var more=IconButton("更多","⋯",(_,_)=>ToggleTodoTools(item.Id));
        more.Width=28;more.Height=TodoToolsToggleHeight;more.FontSize=14;
        System.Windows.Automation.AutomationProperties.SetAutomationId(more,"TodoToolsToggle");
        actions.Children.Add(more);
        actions.Children.Add(IconButton("删除","✕",(_,_)=>DeleteTodo(item)));
        foreach(var button in actions.Children.OfType<Button>())
            System.Windows.Automation.AutomationProperties.SetName(button,(string)button.ToolTip);
        Grid.SetColumn(actions,2);row.Children.Add(actions);

        // 编辑、其余样式和组内置顶放在工具栏；普通排序使用文字拖动。
        var tools=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,1,0,1),
            Visibility=toolsOpen?Visibility.Visible:Visibility.Collapsed};
        var edit=IconButton("编辑","✎",(_,_)=>BeginTodoEdit(item.Id));
        edit.FontFamily=new FontFamily("Segoe UI Symbol");edit.FontSize=11;
        System.Windows.Automation.AutomationProperties.SetName(edit,"编辑");tools.Children.Add(edit);
        var italic=TodoStyleButton("倾斜","I",item.IsItalic,()=>ChangeTodoStyle(item.Id,x=>x with{IsItalic=!x.IsItalic}));
        italic.FontStyle=FontStyles.Italic;tools.Children.Add(italic);
        var daily=TodoStyleButton("每天重复","↻",item.IsDaily,()=>ToggleTodoDaily(item.Id));
        daily.FontFamily=new FontFamily("Segoe UI Symbol");daily.FontSize=11;tools.Children.Add(daily);
        foreach(var (color,label) in TodoColors)
        {
            var selected=color==item.TextColor;
            var swatch=IconButton(label,"●",
                (_,_)=>ChangeTodoStyle(item.Id,x=>x with{TextColor=color}));
            swatch.Tag=color;swatch.FontSize=12;swatch.Foreground=TodoColorBrush(color);
            swatch.Background=selected?_theme.InputBackground:Brushes.Transparent;
            swatch.BorderBrush=_theme.Foreground;swatch.BorderThickness=new Thickness(selected?1:0);
            System.Windows.Automation.AutomationProperties.SetName(swatch,label);
            if(selected)System.Windows.Automation.AutomationProperties.SetItemStatus(swatch,"已选中");
            tools.Children.Add(swatch);
        }
        if(!item.IsDone)
        {
            tools.Children.Add(new Border{Width=1,Height=11,Margin=new Thickness(5,0,4,0),Background=_theme.Border,VerticalAlignment=VerticalAlignment.Center});
            var first=all.First(x=>!x.IsDone&&x.TextColor==item.TextColor).Id==item.Id;
            var top=IconButton("一键置顶","⤒",(_,_)=>MoveTodoToTop(item.Id),!first);
            top.FontFamily=new FontFamily("Segoe UI Symbol");top.FontSize=12;
            System.Windows.Automation.AutomationProperties.SetName(top,"置顶到同色组首");tools.Children.Add(top);
        }
        Grid.SetRow(tools,1);Grid.SetColumn(tools,1);Grid.SetColumnSpan(tools,2);row.Children.Add(tools);
        if(separate)
        {
            var line=new Border{Height=1,Margin=new Thickness(0,-1,0,0),Background=_theme.Border,
                VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Opacity=.55};
            Grid.SetColumnSpan(line,3);row.Children.Add(line);
        }
        var view=new TodoRowView(row,content as TextBlock,actions,more,tools,bold,italic);
        _todoRowViews.Add(item.Id,view);ApplyTodoToolsState(item.Id,view);
        if(!editing)
        {
            row.MouseEnter+=(_,_)=>{view.Hovered=true;ApplyTodoToolsState(item.Id,view);};
            row.MouseLeave+=(_,_)=>{view.Hovered=false;ApplyTodoToolsState(item.Id,view);};
        }
        return row;
    }

    private TextBox TodoEditor(TodoItem item)
    {
        var box=new TextBox
        {
            Text=_todoEditDraft??item.Text,FontSize=11.5,Padding=new Thickness(2,0,2,0),
            VerticalContentAlignment=VerticalAlignment.Center,ToolTip="Enter 保存，Esc 取消",
            Background=_theme.InputBackground,Foreground=_theme.Foreground,
            BorderBrush=_theme.Foreground,BorderThickness=new Thickness(1)
        };
        ToolTipService.SetPlacement(box,PlacementMode.Top);
        System.Windows.Automation.AutomationProperties.SetName(box,"编辑待办");
        box.KeyDown+=(_,e)=>
        {
            if(e.Key==Key.Enter){CommitTodoEdit();e.Handled=true;}
            else if(e.Key==Key.Escape){CancelTodoEdit();e.Handled=true;}
        };
        // 点到浮窗外面或别的输入框就保存。整表重建时旧编辑框也会失焦，但它已不是当前编辑框，按身份过滤掉。
        box.LostKeyboardFocus+=(_,_)=>{if(ReferenceEquals(box,_todoEditor))CommitTodoEdit();};
        _todoEditor=box;
        return box;
    }

    private void BeginTodoEdit(long id)
    {
        if(_todoEditingId==id){FocusTodoEditor();return;}
        SavePendingTodoEdit();
        _todoEditingId=id;_todoEditDraft=null;_todoToolsId=null;
        RefreshTodoKeepingScroll();
        FocusTodoEditor(selectAll:true);
    }

    private void CommitTodoEdit()
    {
        if(SavePendingTodoEdit())RefreshTodoKeepingScroll();
    }

    private void CancelTodoEdit()
    {
        if(_todoEditingId is null)return;
        _todoEditingId=null;_todoEditDraft=null;_todoEditor=null;
        RefreshTodoKeepingScroll();
    }

    /// <summary>把进行中的编辑写库并结束编辑状态（不刷新界面）；没有进行中的编辑时返回 false。</summary>
    private bool SavePendingTodoEdit()
    {
        if(_todoEditingId is not { } id)return false;
        var text=(_todoEditor?.Text??_todoEditDraft??"").Trim();
        _todoEditingId=null;_todoEditDraft=null;_todoEditor=null;
        // 清空等同取消：编辑框不是删除入口，删除要走 ✕ 才能撤销。
        if(text.Length==0)return true;
        try
        {
            // 按点击时的最新数据判断，事项在编辑期间被删掉也不会写回或复活。
            var current=_db.ListTodo().FirstOrDefault(x=>x.Id==id);
            if(current is not null&&current.Text!=text)_db.UpdateTodoText(id,text);
        }
        catch(Exception ex)
        {
            DiagnosticLog.Write("todo","edit.failed",ex.GetType().Name,"Error");
            ShowTodoNotice("修改保存失败，请重试");
        }
        return true;
    }

    private void FocusTodoEditor(bool selectAll=false)
    {
        var box=_todoEditor;
        if(box is null)return;
        void Apply()
        {
            if(!ReferenceEquals(box,_todoEditor))return;
            // ShowActivated=false 的浮窗要先显式激活才能接键盘输入，和新增输入框同一个道理。
            Activate();box.Focus();
            if(selectAll)box.SelectAll();else box.CaretIndex=box.Text.Length;
        }
        Apply();
        // 新行刚插进可视树、还没布局时拿不到焦点，等布局完成再试一次。
        if(!box.IsKeyboardFocusWithin)Dispatcher.BeginInvoke(Apply,DispatcherPriority.Loaded);
    }

    private void ToggleTodoTools(long id)
    {
        if(!_todoRowViews.TryGetValue(id,out var view)||view.Text is null)return;
        var previous=_todoToolsId;
        _todoToolsId=previous==id?null:id;
        _todoColorPopup.IsOpen=false;
        if(previous is { } old&&old!=id&&_todoRowViews.TryGetValue(old,out var oldView))ApplyTodoToolsState(old,oldView);
        ApplyTodoToolsState(id,view);
        // 末行展开后工具栏可能落到滚动区外，布局完成后把它带进视野。
        if(_todoToolsId==id)Dispatcher.BeginInvoke(()=>
        {
            if(_todoToolsId==id&&_todoRowViews.TryGetValue(id,out var current)&&ReferenceEquals(current,view))view.Row.BringIntoView();
        },DispatcherPriority.Loaded);
    }

    private void ApplyTodoToolsState(long id,TodoRowView view)
    {
        var open=view.Text is not null&&_todoToolsId==id;
        var showActions=view.Text is not null&&(open||view.Hovered);
        view.Row.Background=showActions?_theme.InputBackground:Brushes.Transparent;
        view.Actions.Visibility=showActions?Visibility.Visible:Visibility.Collapsed;
        view.Tools.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        view.More.Content=open?"▴":"⋯";
        view.More.ToolTip=open?"收起工具栏":"更多";
        System.Windows.Automation.AutomationProperties.SetName(view.More,(string)view.More.ToolTip);
        ApplyTodoButtonState(view.More,open);
    }

    private void RefreshTodoKeepingScroll()
    {
        var offset=_todoScroll.VerticalOffset;RefreshTodo();_todoScroll.ScrollToVerticalOffset(offset);
    }

    private Button TodoStyleButton(string label,string glyph,bool active,Action apply)
    {
        var button=IconButton(label,glyph,(_,_)=>apply());
        System.Windows.Automation.AutomationProperties.SetName(button,label);
        ApplyTodoButtonState(button,active);
        return button;
    }

    private void ApplyTodoButtonState(Button button,bool active)
    {
        button.Tag=active;
        button.Background=active?_theme.InputBackground:Brushes.Transparent;
        button.Foreground=active?_theme.Foreground:_theme.Muted;
        button.BorderBrush=_theme.Border;button.BorderThickness=new Thickness(active?1:0);
    }

    private void ChangeTodoStyle(long id,Func<TodoItem,TodoItem> change)
    {
        try
        {
            var current=_db.ListTodo().FirstOrDefault(x=>x.Id==id);
            if(current is null)return;
            var updated=change(current);
            if(updated==current)return;
            if(updated.TextColor!=current.TextColor)
            {
                _db.ChangeTodoColor(id,updated.TextColor);
                if(!current.IsDone)OpenTodoGroupForItem(updated.TextColor);
                RefreshTodoKeepingScroll();BringTodoIntoView(id);return;
            }
            _db.UpdateTodoStyle(id,updated.IsBold,updated.IsItalic,updated.TextColor);
            // Keep the same visual row and hit targets; styling is not a reorder or an undo step.
            if(_todoRowViews.TryGetValue(id,out var view))
            {
                var brush=TodoColorBrush(updated.TextColor);
                if(view.Text is { } label)
                {
                    label.FontWeight=updated.IsBold?FontWeights.Bold:FontWeights.Normal;
                    label.FontStyle=updated.IsItalic?FontStyles.Italic:FontStyles.Normal;
                    label.Foreground=brush;
                }
                ApplyTodoButtonState(view.Bold,updated.IsBold);ApplyTodoButtonState(view.Italic,updated.IsItalic);
            }
        }
        catch(Exception ex)
        {
            DiagnosticLog.Write("todo","style.failed",ex.GetType().Name,"Error");
            ShowTodoNotice("样式保存失败，请重试");
        }
    }

    private Border BuildTodoPalette(TodoTextColor selected,Action<TodoTextColor> apply)
    {
        var grid=new UniformGrid{Columns=3};
        foreach(var (color,label) in TodoColors)
        {
            var content=new StackPanel{Orientation=Orientation.Horizontal};
            content.Children.Add(new TextBlock{Text="●",Foreground=TodoColorBrush(color),Margin=new Thickness(0,0,4,0)});
            content.Children.Add(new TextBlock{Text=label,Foreground=_theme.Foreground});
            var button=new Button{Content=content,Tag=color,ToolTip=label,MinWidth=60,Height=26,FontSize=11.5,
                Margin=new Thickness(2),Padding=new Thickness(4,0,4,0),
                Background=_theme.InputBackground,BorderBrush=_theme.Border,BorderThickness=new Thickness(color==selected?2:0)};
            ToolTipService.SetPlacement(button,PlacementMode.Top);
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            button.Click+=(_,_)=>{_todoColorPopup.IsOpen=false;apply(color);};
            grid.Children.Add(button);
        }
        var palette=new Border{Child=grid,Padding=new Thickness(4),Background=_theme.Background,
            BorderBrush=_theme.Border,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(4)};
        palette.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){_todoColorPopup.IsOpen=false;e.Handled=true;}};
        return palette;
    }

    private Brush TodoColorBrush(TodoTextColor color)
    {
        var dark=_settings.MonitorTheme==MonitorTheme.Dark;
        var value=color switch
        {
            TodoTextColor.Red=>dark?Color.FromRgb(255,142,142):Color.FromRgb(174,37,48),
            TodoTextColor.Orange=>dark?Color.FromRgb(255,184,107):Color.FromRgb(150,74,0),
            TodoTextColor.Green=>dark?Color.FromRgb(128,213,151):Color.FromRgb(28,116,62),
            TodoTextColor.Blue=>dark?Color.FromRgb(135,190,255):Color.FromRgb(25,89,164),
            TodoTextColor.Purple=>dark?Color.FromRgb(208,165,255):Color.FromRgb(119,56,166),
            _=>(Color?)null
        };
        if(value is null)return _theme.Foreground;
        var brush=new SolidColorBrush(value.Value);brush.Freeze();return brush;
    }

    private void MoveTodoToTop(long id)
    {
        var items=_db.ListTodo();var item=items.FirstOrDefault(x=>x.Id==id&&!x.IsDone);
        if(item is null)return;
        var first=items.First(x=>!x.IsDone&&x.TextColor==item.TextColor);
        if(ApplyTodoDrop(TodoBoardOrder.Resolve(items,_todoGroups,id,first.Id,false)))BringTodoIntoView(id);
    }

    private Button IconButton(string tip,string glyph,RoutedEventHandler click,bool enabled=true)
    {
        var button=new Button
        {
            Content=glyph,ToolTip=tip,FontSize=10,Width=17,Height=17,Padding=new Thickness(0),
            Margin=new Thickness(1,0,0,0),Background=Brushes.Transparent,BorderThickness=new Thickness(0),
            Foreground=_theme.Muted,Cursor=Cursors.Hand,VerticalAlignment=VerticalAlignment.Center,Focusable=false
        };
        // 不用 IsEnabled=false：默认模板的禁用态会画一个灰色方块，在浮窗里很脏。
        if(!enabled){button.Opacity=.25;button.IsHitTestVisible=false;button.Cursor=Cursors.Arrow;}
        ToolTipService.SetPlacement(button,PlacementMode.Top);
        button.Click+=click;return button;
    }

    // ---------- 流量条（外观保持不变） ----------

    private (Border Block,Button Chevron) BuildMonitorBlock()
    {
        var grid=new Grid{Margin=new Thickness(7,4,7,4)};
        grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        grid.RowDefinitions.Add(new());grid.RowDefinitions.Add(new());
        Cell(grid,0,0,Triangle(_theme.Up,true),_up,_theme.Foreground);
        Cell(grid,0,1,Triangle(_theme.Down,false),_down,_theme.Foreground);
        Cell(grid,1,0,Chip(_theme.Cpu),_cpu,_theme.Foreground);
        Cell(grid,1,1,Memory(_theme.Ram),_ram,_theme.Foreground);

        var chevron=new Button
        {
            Content="▴",ToolTip="展开 / 折叠待办",FontSize=10,Width=18,Padding=new Thickness(0),
            Background=Brushes.Transparent,BorderThickness=new Thickness(0),Foreground=_theme.Muted,
            Cursor=Cursors.Hand,VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed
        };
        ToolTipService.SetPlacement(chevron,PlacementMode.Top);
        chevron.Click+=(_,_)=>ToggleTodo();
        Grid.SetColumn(chevron,2);Grid.SetRowSpan(chevron,2);grid.Children.Add(chevron);

        var block=new Border
        {
            Background=_theme.Background,BorderBrush=_theme.Border,BorderThickness=new Thickness(1),
            // 窗口变宽时这一块会因为布局取整少 1px，导致展开/折叠时流量条上下抖一个像素。钉死最小高度即可。
            CornerRadius=new CornerRadius(3),Child=grid,MinHeight=44
        };
        EnableDrag(block);
        return (block,chevron);
    }

    private static void Cell(Grid grid,int row,int column,UIElement icon,TextBlock value,Brush foreground)
    {
        value.Text="—";value.FontSize=11.5;value.Margin=new Thickness(4,0,0,0);
        value.Foreground=foreground;value.VerticalAlignment=VerticalAlignment.Center;
        var panel=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(1,1,1,1),VerticalAlignment=VerticalAlignment.Center};
        panel.Children.Add(icon);panel.Children.Add(value);
        Grid.SetRow(panel,row);Grid.SetColumn(panel,column);grid.Children.Add(panel);
    }

    private static UIElement Triangle(Brush brush,bool pointingUp)=>new System.Windows.Shapes.Polygon
    {
        Points=pointingUp?new PointCollection{new(5,0),new(10,9),new(0,9)}:new PointCollection{new(0,0),new(10,0),new(5,9)},
        Fill=brush,VerticalAlignment=VerticalAlignment.Center
    };

    private static UIElement Chip(Brush brush)
    {
        var outer=new System.Windows.Shapes.Rectangle{Width=11,Height=11,RadiusX=2,RadiusY=2,Stroke=brush,StrokeThickness=1.4};
        var inner=new System.Windows.Shapes.Rectangle{Width=4,Height=4,Fill=brush,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        return new Grid{Width=11,Height=11,VerticalAlignment=VerticalAlignment.Center,Children={outer,inner}};
    }

    private static UIElement Memory(Brush brush)
    {
        var body=new System.Windows.Shapes.Rectangle{Width=12,Height=9,RadiusX=1,RadiusY=1,Fill=brush};
        var bars=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        for(var i=0;i<3;i++)bars.Children.Add(new System.Windows.Shapes.Rectangle{Width=1.6,Height=5,Fill=Brushes.White,Margin=new Thickness(1,0,1,0)});
        return new Grid{Width=12,Height=9,VerticalAlignment=VerticalAlignment.Center,Children={body,bars}};
    }
}

internal sealed record DockTheme(Brush Background,Brush Border,Brush Foreground,Brush Muted,Brush InputBackground,
    Brush Up,Brush Down,Brush Cpu,Brush Ram)
{
    public static DockTheme For(MonitorTheme theme)
    {
        var dark=theme==MonitorTheme.Dark;
        Brush B(Color c){var brush=new SolidColorBrush(c);brush.Freeze();return brush;}
        return new(
            B(dark?Color.FromArgb(232,28,28,32):Color.FromRgb(232,242,252)),
            B(dark?Color.FromArgb(232,70,70,78):Color.FromRgb(124,169,206)),
            B(dark?Colors.White:Color.FromRgb(31,95,160)),
            B(dark?Color.FromRgb(150,150,158):Color.FromRgb(112,146,180)),
            B(dark?Color.FromArgb(255,44,44,50):Color.FromRgb(248,252,255)),
            B(Color.FromRgb(240,138,40)),
            B(Color.FromRgb(63,165,68)),
            B(dark?Color.FromRgb(120,200,120):Color.FromRgb(63,165,68)),
            B(dark?Color.FromRgb(110,190,170):Color.FromRgb(53,160,128)));
    }
}

internal sealed class ToastWindow : Window
{
    public ToastWindow(string text,Action? click=null)
    {
        Width=320;Height=64;WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ShowInTaskbar=false;Topmost=true;ShowActivated=false;
        Left=SystemParameters.WorkArea.Right-Width-18;Top=SystemParameters.WorkArea.Bottom-Height-18;
        var b=new Border{Background=new SolidColorBrush(Color.FromArgb(240,35,35,38)),CornerRadius=new CornerRadius(9),Padding=new Thickness(12)};b.Child=new TextBlock{Text=text,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap};Content=b;
        if(click is not null)MouseLeftButtonUp+=(_,_)=>{click();Close();};Loaded+=async(_,_)=>{await Task.Delay(2600);if(IsVisible)Close();};
    }
}

internal sealed class SettingsWindow : Window
{
    private readonly GtoolsSettings _s;private readonly SettingsStore _store;private readonly Dictionary<string,CheckBox> _checks=new();
    private readonly Func<CancellationToken,Task<GoogleChannelTestResult>> _testGoogle;
    private readonly Func<GtoolsSettings,CancellationToken,Task<string>>? _testAi;
    private readonly TextBlock _googleTestStatus=Ui.Text("测试只发送固定合成文字，不发送 OCR、剪贴板或生词内容。",12);
    private readonly TextBlock _aiTestStatus=Ui.Text("填好地址、模型和 Key 后可以先测试再保存；测试只发送一句固定的合成文字。",12);
    private readonly TextBox _base=new(),_model=new(),_key=new(),_prompt=new(){AcceptsReturn=true,Height=64};
    private readonly TextBox _ocrKey=new(),_translateKey=new(),_longKey=new(),_clipKey=new(),_clipLimit=new();
    private readonly TextBox _longFrames=new();
    private readonly TextBox _todoRows=new();
    public event EventHandler? SettingsChanged;
    public SettingsWindow(GtoolsSettings settings,SettingsStore store,Func<CancellationToken,Task<GoogleChannelTestResult>> testGoogle,
        Func<GtoolsSettings,CancellationToken,Task<string>>? testAi=null, Action<Window>? showTodoBackup=null, TodoSyncService? sync=null)
    {
        _s=settings;_store=store;_testGoogle=testGoogle;_testAi=testAi;Title="Gtools · 设置";Width=620;Height=680;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto};var p=new StackPanel{Margin=new Thickness(16)};scroll.Content=p;
        p.Children.Add(Ui.Text("模块",20,FontWeights.SemiBold));
        AddCheck(p,"开机启动",nameof(_s.StartWithWindows),_s.StartWithWindows);AddCheck(p,"OCR",nameof(_s.OcrEnabled),_s.OcrEnabled);AddCheck(p,"截图翻译",nameof(_s.TranslationEnabled),_s.TranslationEnabled);AddCheck(p,"聊天长截图",nameof(_s.LongShotEnabled),_s.LongShotEnabled);AddCheck(p,"历史剪贴板",nameof(_s.ClipboardEnabled),_s.ClipboardEnabled);AddCheck(p,"性能悬浮条",nameof(_s.MonitorEnabled),_s.MonitorEnabled);AddCheck(p,"锁定性能悬浮条位置",nameof(_s.MonitorLocked),_s.MonitorLocked);
        p.Children.Add(Ui.Text("快捷键",20,FontWeights.SemiBold));var keys=new Grid();for(var i=0;i<4;i++)keys.ColumnDefinitions.Add(new());AddKey(keys,0,"OCR",_ocrKey,_s.OcrHotkey);AddKey(keys,1,"翻译",_translateKey,_s.TranslateHotkey);AddKey(keys,2,"长截图",_longKey,_s.LongShotHotkey);AddKey(keys,3,"剪贴板",_clipKey,_s.ClipboardHotkey);p.Children.Add(keys);p.Children.Add(Ui.Text("快捷键修改后重启 Gtools 生效；` 键写作 Oem3。",12));AddField(p,"剪贴板保留条数（收藏不计入清理）",_clipLimit,_s.ClipboardLimit.ToString(CultureInfo.InvariantCulture));
        p.Children.Add(Ui.Text("长截图适配",20,FontWeights.SemiBold));var longProfiles=new ComboBox{ItemsSource=Enum.GetValues<LongShotCaptureProfile>(),SelectedItem=_s.LongShotProfile,Margin=new Thickness(3)};longProfiles.SelectionChanged+=(_,_)=>_s.LongShotProfile=(LongShotCaptureProfile)(longProfiles.SelectedItem??LongShotCaptureProfile.WeChat4);p.Children.Add(longProfiles);
        p.Children.Add(Ui.Text("长截图采用手动滚动、逐帧确认；保留至少半屏重叠。本轮优先验证微信，QQ/Generic 尚未验收。",12));
        AddCheck(p,"向上滚动采集较早消息；取消则向下采集较晚消息",nameof(_s.LongShotScrollUp),_s.LongShotScrollUp);
        AddField(p,"单张长图最多采集帧数",_longFrames,_s.LongShotMaxFrames.ToString(CultureInfo.InvariantCulture));
        p.Children.Add(Ui.Text("翻译 Provider",20,FontWeights.SemiBold));
        var providers=new ComboBox{ItemsSource=new[]{"google-web","youdao-web","openai-compatible"},SelectedItem=_s.TranslationProvider,Margin=new Thickness(3)};providers.SelectionChanged+=(_,_)=>_s.TranslationProvider=providers.SelectedItem?.ToString()??"google-web";p.Children.Add(providers);
        p.Children.Add(Ui.Text("google-web 与 youdao-web 是免密钥的非官方网页通道，可能随时失效；openai-compatible 是下面填写的 AI 接口。三者都只发送 OCR 后的文字，不上传截图。Google 请求跟随当前系统代理或 TUN，在 translate.google.com 与 translate.googleapis.com 两个入口之间自动切换，不使用第三方公共中转，也不会绕过代理。翻译窗口里的“多引擎对照”会同时请求所有可用引擎。",12));
        var googleTest=new Button{Content="测试 Google 通道",HorizontalAlignment=HorizontalAlignment.Left};googleTest.Click+=async(_,_)=>await TestGoogleAsync(googleTest);p.Children.Add(googleTest);
        _googleTestStatus.Foreground=new SolidColorBrush(Color.FromRgb(80,90,105));p.Children.Add(_googleTestStatus);
        AddCheck(p,"默认通道失败时自动改用备用通道（Google ↔ 已填写 Key 的 AI 接口；不会自动改用有道）",nameof(_s.TranslationAutoFallback),_s.TranslationAutoFallback);
        p.Children.Add(Ui.Text("AI 接口（OpenAI 兼容，可选）",15,FontWeights.SemiBold));
        p.Children.Add(Ui.Text("填入自己的 API Key 后，可以把它设为默认通道，或留作 Google 被限流时的自动备用。Key 用 Windows 当前账户加密后保存在本机，不会写入日志。",12));
        var preset=new Button{Content="填入 DeepSeek 预设（地址与模型）",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(3)};
        preset.Click+=(_,_)=>{_base.Text=OpenAiTranslationProvider.DeepSeekBaseUrl;_model.Text=OpenAiTranslationProvider.DeepSeekModel;};p.Children.Add(preset);
        AddField(p,"接口地址",_base,_s.OpenAiBaseUrl);AddField(p,"模型",_model,_s.OpenAiModel);
        AddField(p,string.IsNullOrWhiteSpace(_s.OpenAiKeyProtected)?"API Key（尚未填写）":"API Key（已保存；留空表示不修改）",_key,"");
        AddField(p,"系统提示词",_prompt,_s.OpenAiPrompt);
        var aiTest=new Button{Content="测试 AI 接口",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(3)};aiTest.Click+=async(_,_)=>await TestAiAsync(aiTest);p.Children.Add(aiTest);
        _aiTestStatus.Foreground=new SolidColorBrush(Color.FromRgb(80,90,105));p.Children.Add(_aiTestStatus);
        AddCheck(p,"加入生词本时自动查词（有道词典 + dictionaryapi.dev）",nameof(_s.DictionaryLookupEnabled),_s.DictionaryLookupEnabled);
        p.Children.Add(Ui.Text("性能悬浮条",20,FontWeights.SemiBold));
        var monitorThemes=new ComboBox{ItemsSource=Enum.GetValues<MonitorTheme>(),SelectedItem=_s.MonitorTheme,Margin=new Thickness(3)};
        monitorThemes.SelectionChanged+=(_,_)=>_s.MonitorTheme=(MonitorTheme)(monitorThemes.SelectedItem??MonitorTheme.Light);
        p.Children.Add(monitorThemes);
        p.Children.Add(Ui.Text("Light 是浅蓝双行样式，Dark 是深色样式。切换后需要重启 Gtools 才会重建悬浮窗。",12));
        AddCheck(p,"待办清单（拼在流量条上方）",nameof(_s.TodoEnabled),_s.TodoEnabled);
        AddCheck(p,"启动时展开待办；折叠后只显示流量条",nameof(_s.TodoExpanded),_s.TodoExpanded);
        AddField(p,"待办最多显示几行（超出后在块内滚动）",_todoRows,_s.TodoVisibleRows.ToString(CultureInfo.InvariantCulture));
        p.Children.Add(Ui.Text("流量条右侧的小箭头可以随时折叠/展开待办；折叠且还有未完成项时箭头上会显示条数。托盘菜单里也有开关。",12));
        if(showTodoBackup is not null)
        {
            var backup=Ui.Button("待办备份…",(_,_)=>showTodoBackup(this));
            backup.HorizontalAlignment=HorizontalAlignment.Left;
            p.Children.Add(backup);
        }
        if (sync != null)
        {
            var connect = Ui.Button("课程表待办同步…", (_,_) => sync.Show(this));
            connect.HorizontalAlignment = HorizontalAlignment.Left;
            p.Children.Add(connect);
        }
        p.Children.Add(BuildVersionPanel());
        var save=Ui.Button("保存并应用",async(_,_)=>{Apply();await _store.SaveAsync();SettingsChanged?.Invoke(this,EventArgs.Empty);DialogResult=true;});p.Children.Add(save);Content=scroll;
    }
    private static UIElement BuildVersionPanel()
    {
        var app=ApplicationIdentity.Current;
        var stack=new StackPanel();
        var title=Ui.Text($"当前运行版本  {app.FileVersion}",14,FontWeights.SemiBold);title.Foreground=new SolidColorBrush(Color.FromRgb(45,108,178));stack.Children.Add(title);
        stack.Children.Add(Ui.Text("当前 Gtools.exe 位置",12,FontWeights.SemiBold));
        stack.Children.Add(new TextBox{Text=app.ExecutablePath,IsReadOnly=true,BorderThickness=new Thickness(0),Background=Brushes.Transparent,FontSize=12,TextWrapping=TextWrapping.Wrap,Padding=new Thickness(4,2,4,5)});
        var open=Ui.Button("打开程序所在目录",(_,_)=>OpenApplicationFolder(app.ExecutablePath));open.HorizontalAlignment=HorizontalAlignment.Left;open.Padding=new Thickness(10,5,10,5);stack.Children.Add(open);
        return new Border{Background=new SolidColorBrush(Color.FromRgb(235,244,255)),BorderBrush=new SolidColorBrush(Color.FromRgb(148,188,226)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=new Thickness(10),Margin=new Thickness(3,14,3,10),Child=stack};
    }
    private static void OpenApplicationFolder(string executablePath)
    {
        try
        {
            var directory=Path.GetDirectoryName(executablePath);
            if(string.IsNullOrWhiteSpace(directory)||!Directory.Exists(directory))throw new DirectoryNotFoundException("找不到当前程序所在目录。");
            var start=new ProcessStartInfo("explorer.exe"){UseShellExecute=true};start.ArgumentList.Add(directory);Process.Start(start);
        }
        catch(Exception ex){MessageBox.Show(ex.Message,"Gtools");}
    }
    private async Task TestGoogleAsync(Button button)
    {
        button.IsEnabled=false;_googleTestStatus.Text="正在通过当前系统代理 / TUN 测试 Google…";_googleTestStatus.Foreground=new SolidColorBrush(Color.FromRgb(45,108,178));
        try
        {
            var result=await _testGoogle(CancellationToken.None);
            var status=result.StatusCode is null?"":$" · HTTP {(int)result.StatusCode}";
            var cooldown=result.CooldownRemaining is {} remaining?$" · 冷却约 {Math.Ceiling(remaining.TotalSeconds):0} 秒":"";
            _googleTestStatus.Text=result.Message+status+cooldown;
            _googleTestStatus.Foreground=result.Success?new SolidColorBrush(Color.FromRgb(38,125,91)):Brushes.Firebrick;
        }
        catch(Exception ex){_googleTestStatus.Text="测试失败："+ex.Message;_googleTestStatus.Foreground=Brushes.Firebrick;}
        finally{button.IsEnabled=true;}
    }
    /// <summary>用窗口里当前填写的值测试，还没点“保存并应用”也能测；没重新输入 Key 时沿用已保存的那个。</summary>
    internal GtoolsSettings AiCandidate()=>new()
    {
        OpenAiBaseUrl=_base.Text.Trim(),OpenAiModel=_model.Text.Trim(),OpenAiPrompt=_prompt.Text,
        OpenAiKeyProtected=string.IsNullOrWhiteSpace(_key.Text)?_s.OpenAiKeyProtected:SecretProtector.Protect(_key.Text.Trim())
    };
    private async Task TestAiAsync(Button button)
    {
        if(_testAi is null)return;
        button.IsEnabled=false;_aiTestStatus.Text="正在测试 AI 接口…";_aiTestStatus.Foreground=new SolidColorBrush(Color.FromRgb(45,108,178));
        try{_aiTestStatus.Text=await _testAi(AiCandidate(),CancellationToken.None);_aiTestStatus.Foreground=new SolidColorBrush(Color.FromRgb(38,125,91));}
        catch(Exception ex){_aiTestStatus.Text="测试失败："+ex.Message;_aiTestStatus.Foreground=Brushes.Firebrick;}
        finally{button.IsEnabled=true;}
    }
    private void AddCheck(Panel p,string label,string key,bool value){var c=new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(5)};_checks[key]=c;p.Children.Add(c);}
    private static void AddKey(Grid grid,int column,string label,TextBox box,string value){var p=new StackPanel();p.Children.Add(Ui.Text(label,12));box.Text=value;p.Children.Add(box);Grid.SetColumn(p,column);grid.Children.Add(p);}
    private static void AddField(Panel p,string label,TextBox box,string value){p.Children.Add(Ui.Text(label,12));box.Text=value;p.Children.Add(box);}
    private void Apply()
    {
        _s.StartWithWindows=Get(nameof(_s.StartWithWindows));_s.OcrEnabled=Get(nameof(_s.OcrEnabled));_s.TranslationEnabled=Get(nameof(_s.TranslationEnabled));_s.LongShotEnabled=Get(nameof(_s.LongShotEnabled));_s.ClipboardEnabled=Get(nameof(_s.ClipboardEnabled));_s.MonitorEnabled=Get(nameof(_s.MonitorEnabled));_s.MonitorLocked=Get(nameof(_s.MonitorLocked));
        _s.OcrHotkey=_ocrKey.Text.Trim();_s.TranslateHotkey=_translateKey.Text.Trim();_s.LongShotHotkey=_longKey.Text.Trim();_s.ClipboardHotkey=_clipKey.Text.Trim();if(int.TryParse(_clipLimit.Text,out var limit))_s.ClipboardLimit=Math.Clamp(limit,50,10000);
        _s.LongShotScrollUp=Get(nameof(_s.LongShotScrollUp));if(int.TryParse(_longFrames.Text,out var maxFrames))_s.LongShotMaxFrames=Math.Clamp(maxFrames,2,400);
        _s.DictionaryLookupEnabled=Get(nameof(_s.DictionaryLookupEnabled));_s.TranslationAutoFallback=Get(nameof(_s.TranslationAutoFallback));
        _s.TodoEnabled=Get(nameof(_s.TodoEnabled));_s.TodoExpanded=Get(nameof(_s.TodoExpanded));
        if(int.TryParse(_todoRows.Text,out var rows))_s.TodoVisibleRows=Math.Clamp(rows,1,20);
        _s.OpenAiBaseUrl=_base.Text.Trim();_s.OpenAiModel=_model.Text.Trim();_s.OpenAiPrompt=_prompt.Text;if(!string.IsNullOrWhiteSpace(_key.Text))_s.OpenAiKeyProtected=SecretProtector.Protect(_key.Text.Trim());
    }
    private bool Get(string key)=>_checks[key].IsChecked==true;
}


internal sealed class LongShotPreviewWindow : Window
{
    private readonly CancellationTokenSource _lifetime=new();
    public LongShotPreviewWindow(LongShotResponse r,LongShotWorkerClient worker)
    {
        Title="Gtools · 长截图预览";Width=780;Height=700;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Closed+=(_,_)=>_lifetime.Cancel();
        var root=new DockPanel{Margin=new Thickness(8)};var top=new WrapPanel();
        var notice=Ui.Text(r.Warnings.Length==0?"已按逐帧确认的接缝完成拼接。请检查完整图后使用。":"⚠ "+string.Join("；",r.Warnings),13,r.Warnings.Length==0?FontWeights.Normal:FontWeights.SemiBold);
        if(r.Warnings.Length>0)notice.Foreground=Brushes.DarkOrange;top.Children.Add(notice);
        if(r.OutputPath is not null)
        {
            top.Children.Add(Ui.Button("打开文件夹",(_,_)=>Process.Start(new ProcessStartInfo("explorer.exe",$"/select,\"{r.OutputPath}\""){UseShellExecute=true})));
            var cutTop=new TextBox{Width=65,Text="0",ToolTip="顶部裁剪像素"};var cutBottom=new TextBox{Width=65,Text="0",ToolTip="底部裁剪像素"};top.Children.Add(Ui.Text("裁首/尾 px",12));top.Children.Add(cutTop);top.Children.Add(cutBottom);
            var cropButton=Ui.Button("另存裁剪版",async(sender,_)=>
            {
                if(!int.TryParse(cutTop.Text,out var a)||!int.TryParse(cutBottom.Text,out var b))return;
                var button=(Button)sender;button.IsEnabled=false;
                try{await SaveCroppedAsync(r,worker,a,b);}
                catch(OperationCanceledException) when(_lifetime.IsCancellationRequested){return;}
                catch(Exception ex){MessageBox.Show(this,"裁剪失败："+ex.Message,"Gtools",MessageBoxButton.OK,MessageBoxImage.Error);}
                finally{button.IsEnabled=true;}
            });
            top.Children.Add(cropButton);
        }
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        if(r.OutputPath is not null&&File.Exists(r.OutputPath)){var image=new Image{Stretch=Stretch.Uniform,Source=LoadPreview(r.OutputPath),HorizontalAlignment=HorizontalAlignment.Center};root.Children.Add(new ScrollViewer{Content=image,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});}
        Content=root;
    }
    internal static BitmapSource LoadPreview(string path,int decodePixelWidth=1200)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Span<byte> header=stackalloc byte[24];stream.ReadExactly(header);stream.Position=0;
        if(!header[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new InvalidDataException("预览需要 PNG 文件。");
        var width=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
        var height=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
        if(width<=0||height<=0)throw new InvalidDataException("图像尺寸无效。");
        var boundedWidth=Math.Max(1,(int)Math.Min(Math.Min(width,decodePixelWidth),Math.Sqrt(4_000_000d*width/height)));
        var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=boundedWidth;image.StreamSource=stream;image.EndInit();image.Freeze();return image;
    }
    private async Task SaveCroppedAsync(LongShotResponse result,LongShotWorkerClient worker,int top,int bottom)
    {
        if(result.OutputPath is null||result.Diagnostics is null)throw new InvalidOperationException("缺少长图尺寸信息，无法安全裁剪。");
        var width=result.Diagnostics.Width;var originalHeight=result.Diagnostics.Height;
        top=Math.Clamp(top,0,originalHeight-1);bottom=Math.Clamp(bottom,0,originalHeight-top-1);
        var dialog=new SaveFileDialog{Filter="PNG 图片|*.png",FileName=Path.GetFileNameWithoutExtension(result.OutputPath)+"-cropped.png"};if(dialog.ShowDialog(this)!=true)return;
        var request=new LongShotCropRequest(Guid.NewGuid().ToString("N"),result.OutputPath,dialog.FileName,0,top,width,originalHeight-top-bottom);
        var response=await worker.CropAsync(request,_lifetime.Token);
        if(!response.Success)throw new InvalidOperationException(response.Error??"裁剪 Worker 返回失败。");
        MessageBox.Show(this,"裁剪版已保存。","Gtools",MessageBoxButton.OK,MessageBoxImage.Information);
    }
}
