using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Gtools.Core;

namespace Gtools.App;

internal sealed class DictionaryLookupWindow : Window
{
    private readonly Func<string, CancellationToken, Task<DictionaryLookup>> _lookup;
    private readonly Action<Window, DictionaryLookup, string> _save;
    private readonly TextBlock _heading = Ui.Text("", 24, FontWeights.SemiBold);
    private readonly TextBlock _status = Ui.Text("", 12);
    private readonly StackPanel _details = new();
    private readonly ScrollViewer _scroll;
    private readonly Button _saveButton;
    private CancellationTokenSource? _request;
    private DictionaryLookup? _result;
    private string _word = "", _context = "";

    internal DictionaryLookupWindow(Func<string, CancellationToken, Task<DictionaryLookup>> lookup,
        Action<Window, DictionaryLookup, string> save)
    {
        _lookup = lookup;
        _save = save;
        Title = "Gtools · 查词";
        Width = 452;
        Height = 500;
        MinWidth = 335;
        MinHeight = 300;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(247, 248, 250));

        var root = new DockPanel { Margin = new Thickness(14) };
        var header = new StackPanel();
        header.Children.Add(_heading);
        header.Children.Add(_status);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var commands = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        commands.Children.Add(Command("重试", async (_, _) => await QueryAsync(_word, _context, force: true)));
        commands.Children.Add(Command("打开剑桥词典", (_, _) => OpenCambridge()));
        _saveButton = Command("加入生词本", (_, _) =>
        {
            if (_result is { } result) _save(this, result, _context);
        });
        _saveButton.IsEnabled = false;
        commands.Children.Add(_saveButton);
        DockPanel.SetDock(commands, Dock.Bottom);
        root.Children.Add(commands);

        _scroll = new ScrollViewer { Content = _details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(_scroll);
        Content = root;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Closed += (_, _) => CancelLookup();
    }

    private static Button Command(string label, RoutedEventHandler click)
    {
        var button = Ui.Button(label, click);
        button.Padding = new Thickness(8, 4, 8, 4);
        button.Margin = new Thickness(4);
        return button;
    }

    internal static string? SelectedWord(string selection)
    {
        var start = 0;
        var end = selection.Length;
        while (start < end && (char.IsWhiteSpace(selection[start]) || char.IsPunctuation(selection[start]))) start++;
        while (end > start && (char.IsWhiteSpace(selection[end - 1]) || char.IsPunctuation(selection[end - 1]))) end--;
        if (end - start is < 1 or > 64) return null;

        var word = selection[start..end].Replace('’', '\'').Replace('‘', '\'').Replace('‐', '-').Replace('‑', '-');
        for (var index = 0; index < word.Length; index++)
        {
            if (char.IsAsciiLetter(word[index])) continue;
            if (word[index] is not ('\'' or '-') || index == 0 || index + 1 == word.Length ||
                !char.IsAsciiLetter(word[index - 1]) || !char.IsAsciiLetter(word[index + 1])) return null;
        }
        return word.ToLowerInvariant();
    }

    internal static string CambridgeUrl(string word) =>
        $"https://dictionary.cambridge.org/dictionary/english-chinese-simplified/{Uri.EscapeDataString(word)}";

    internal async Task QueryAsync(string word, string context, bool force = false)
    {
        if (word.Length == 0) return;
        _context = context;
        if (!force && word == _word && (_request is not null || _result is not null)) return;

        var previous = _request;
        using var request = new CancellationTokenSource();
        _request = request;
        previous?.Cancel();
        _word = word;
        _heading.Text = word;
        _result = null;
        _details.Children.Clear();
        _scroll.ScrollToTop();
        _saveButton.IsEnabled = false;
        _status.Text = "正在查词…";

        try
        {
            var result = await _lookup(word, request.Token);
            if (ReferenceEquals(_request, request)) Display(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            DiagnosticLog.Write("dictionary", "window.lookup.failed", ex.GetType().Name, "Warning");
            if (ReferenceEquals(_request, request)) _status.Text = "查询暂时不可用。可以重试或打开剑桥词典。";
        }
        finally
        {
            if (ReferenceEquals(_request, request)) _request = null;
        }
    }

    internal void CancelLookup()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
    }

    private void Display(DictionaryLookup result)
    {
        if (result.IsEmpty && result.Phonetic.Length == 0 && result.Examples.Length == 0)
        {
            _status.Text = "暂未查到词条，检查拼写后重试，或打开剑桥词典。";
            return;
        }
        _result = result;
        _saveButton.IsEnabled = true;
        var sources = result.Sources.Select(source => source == "有道词典" ? "有道词典（网页通道）" : source);
        var attribution = result.Sources.Length == 0 ? "" : $"来源 · {string.Join("、", sources)}";
        _status.Text = string.IsNullOrWhiteSpace(result.Meaning) ? $"中文释义暂不可用。{attribution}" : attribution;
        AddSection("音标", result.Phonetic);
        AddSection("中文释义", result.Meaning);
        AddSection("英英释义", result.EnglishDefinition);
        AddSection("标签", string.Join("、", result.Tags));
        AddSection("例句", string.Join("\n\n", result.Examples.Select(example =>
            example.Translation.Length == 0 ? example.Source : $"{example.Source}\n{example.Translation}")));
    }

    private void AddSection(string title, string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        _details.Children.Add(Ui.Text(title, 13, FontWeights.SemiBold));
        _details.Children.Add(new TextBox
        {
            Text = content, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 14,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(4, 0, 4, 10)
        });
    }

    private void OpenCambridge()
    {
        if (_word.Length == 0) return;
        try { Process.Start(new ProcessStartInfo(CambridgeUrl(_word)) { UseShellExecute = true }); }
        catch (Exception) { _status.Text = "无法打开浏览器，请检查系统默认浏览器设置。"; }
    }
}
