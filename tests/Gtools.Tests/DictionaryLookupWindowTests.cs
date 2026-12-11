using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Gtools.App;
using Gtools.Core;

namespace Gtools.Tests;

public sealed class DictionaryLookupWindowTests
{
    [Theory]
    [InlineData("VOLATILE", "volatile")]
    [InlineData(" （Volatile!） ", "volatile")]
    [InlineData("Don’t", "don't")]
    [InlineData("well‑known", "well-known")]
    [InlineData("first second", null)]
    [InlineData("one\ntwo", null)]
    [InlineData("ab--cd", null)]
    [InlineData("中文", null)]
    [InlineData("123", null)]
    [InlineData("", null)]
    public void OnlyOneEnglishWordIsAccepted(string input, string? expected)
    {
        Assert.Equal(expected, DictionaryLookupWindow.SelectedWord(input));
        Assert.Null(DictionaryLookupWindow.SelectedWord(new string('a', 65)));
        Assert.EndsWith("/english-chinese-simplified/don%27t", DictionaryLookupWindow.CambridgeUrl("don't"));
    }

    [Fact]
    public Task LateResultCannotOverwriteNewWordAndSavingReusesTheDisplayedLookup() => OnSta(async () =>
    {
        var older = new TaskCompletionSource<DictionaryLookup>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newer = new TaskCompletionSource<DictionaryLookup>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken olderToken = default;
        var calls = 0;
        var saved = 0;
        var lookup = Sample("second");
        var window = new DictionaryLookupWindow((word, token) =>
        {
            calls++;
            if (word != "first") return newer.Task;
            olderToken = token;
            return older.Task;
        }, (_, result, context) =>
        {
            saved++;
            Assert.Same(lookup, result);
            Assert.Equal("另外一条原句", context);
            var entry = new VocabularyEntry(0, result.Word, "", context, "", "", DateTimeOffset.Now);
            var editor = new VocabularyEditWindow(entry, new DictionaryService((_, _) => throw new InvalidOperationException()), result);
            try
            {
                Assert.Equal("second", editor.Word);
                Assert.Equal("合成中文义项", editor.Meaning);
                Assert.Equal("另外一条原句", editor.Context);
                Assert.Equal("/synthetic/", editor.Phonetic);
                Assert.Contains("合成例句", editor.Notes);
            }
            finally { editor.Close(); }
        });
        try
        {
            var first = window.QueryAsync("first", "旧原句");
            await window.QueryAsync("first", "新原句");
            Assert.Equal(1, calls);
            var second = window.QueryAsync("second", "当前原句");
            Assert.True(olderToken.IsCancellationRequested);
            newer.SetResult(lookup);
            await second;
            older.SetResult(Sample("first"));
            await first;
            await window.QueryAsync("second", "另外一条原句");
            Assert.Equal(2, calls);
            var root = (DockPanel)window.Content;
            Assert.Equal("second", ((StackPanel)root.Children[0]).Children.OfType<TextBlock>().First().Text);
            var save = root.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b => Equals(b.Content, "加入生词本"));
            Assert.True(save.IsEnabled);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, saved);
            var retry = root.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b => Equals(b.Content, "重试"));
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, calls);
        }
        finally { window.Close(); }
    });

    private static DictionaryLookup Sample(string word) =>
        new(word, "/synthetic/", "合成中文义项", ["测试"], [new("synthetic example", "合成例句")], "Synthetic definition", ["合成词典"]);

    private static async Task OnSta(Func<Task> body)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await body(); done.TrySetResult(); }
                catch (Exception ex) { done.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(thread.Join(3000));
    }
}
