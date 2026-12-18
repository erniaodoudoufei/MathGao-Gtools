using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Gtools.Core;

namespace Gtools.Tests;

[Collection(TodoUiTestCollection.Name)]
public sealed class TodoDailyUiTests
{
    private static TextBlock Text(TodoTopTests.TodoPanel panel,int row)=>panel.Row(row).Children.OfType<TextBlock>().Single();
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static string Notice(TodoTopTests.TodoPanel panel)=>panel.Field<TextBlock>("_todoCount").Text;
    private static void ToggleDaily(TodoTopTests.TodoPanel panel,int row)
    {
        if(panel.Tools(row).Visibility!=Visibility.Visible)Click(panel.Button(row,"更多"));
        Click(panel.Button(row,"每天重复"));
    }

    [Fact]
    public async Task CheckedDailyItemComesBackInPlaceWhenTheDateChanges()
    {
        var date=DateTime.Today;
        await TodoTopTests.OnSta(panel=>
        {
            var id=panel.IdAt(2);var text=panel.ItemAt(2).Text;
            ToggleDaily(panel,2);
            var row=panel.Index(id);
            Assert.Equal(2,row);Assert.True(panel.ItemAt(row).IsDaily);
            Assert.Equal("↻ "+text,Text(panel,row).Text);
            Assert.Contains("每天重复",(string)Text(panel,row).ToolTip);
            Assert.Equal(true,panel.Button(row,"每天重复").Tag);
            Assert.Equal("已设为每天重复",Notice(panel));
            Assert.Equal(Visibility.Visible,panel.Tools(row).Visibility);
            Assert.Equal(0,panel.Undo.Count);

            panel.Row(row).Children.OfType<CheckBox>().Single().IsChecked=true;
            row=panel.Index(id);
            Assert.True(panel.ItemAt(row).IsDone);
            Assert.Equal(panel.Rows.Children.OfType<Grid>().Count()-1,row);
            Assert.Contains("明天自动恢复",(string)Text(panel,row).ToolTip);

            // 同一天里日期刷新不动任何东西。
            panel.Invoke("SetCalendarVisible",true);
            var rows=panel.Rows.Children.Cast<object>().ToArray();
            panel.Invoke("RefreshTodoCalendar");
            Assert.Equal(rows,panel.Rows.Children.Cast<object>().ToArray());
            Assert.True(panel.ItemAt(panel.Index(id)).IsDone);

            // 浮窗开着跨过零点：回到原位置，取消删除线，滚动位置不变。
            panel.Scroll.ScrollToVerticalOffset(20);panel.Layout();var offset=panel.Scroll.VerticalOffset;
            date=date.AddDays(1);
            panel.Invoke("RefreshTodoCalendar");panel.Layout();
            row=panel.Index(id);
            Assert.Equal(2,row);Assert.False(panel.ItemAt(row).IsDone);Assert.Null(panel.ItemAt(row).CompletedAt);
            Assert.Null(Text(panel,row).TextDecorations);Assert.Equal(1,Text(panel,row).Opacity);
            Assert.Equal("↻ "+text,Text(panel,row).Text);
            Assert.Equal(offset,panel.Scroll.VerticalOffset);
            panel.Invoke("ClearTodoNotice");Assert.Equal("12项",Notice(panel)); // 恢复后重新算进未完成
        },today:()=>date);
    }

    [Fact]
    public Task TurningDailyOffRestoresThePlainRow()=>TodoTopTests.OnSta(panel=>
    {
        var id=panel.IdAt(5);var text=panel.ItemAt(5).Text;
        ToggleDaily(panel,5);ToggleDaily(panel,panel.Index(id));
        var row=panel.Index(id);
        Assert.False(panel.ItemAt(row).IsDaily);
        Assert.Equal(text,Text(panel,row).Text);Assert.Equal(text,Text(panel,row).ToolTip);
        Assert.Equal(false,panel.Button(row,"每天重复").Tag);
        Assert.Equal("已取消每天重复",Notice(panel));
    });

    [Fact]
    public async Task MakingALongFinishedItemDailyBringsItBackRightAway()
    {
        // 面板里的「今天」比真实时间晚两天，相当于这条事项是两天前勾掉的。
        var date=DateTime.Today.AddDays(2);
        await TodoTopTests.OnSta(panel=>
        {
            var id=panel.IdAt(4);panel.Db.SetTodoDone(id,true);panel.Refresh();
            var row=panel.Index(id);Assert.True(panel.ItemAt(row).IsDone);
            ToggleDaily(panel,row);
            row=panel.Index(id);
            Assert.Equal(4,row);Assert.False(panel.ItemAt(row).IsDone);Assert.True(panel.ItemAt(row).IsDaily);
        },today:()=>date);
    }

    [Fact]
    public Task ClearCompletedKeepsDailyItemsAndSaysWhy()=>TodoTopTests.OnSta(panel=>
    {
        var daily=panel.IdAt(0);panel.Db.SetTodoDaily(daily,true);panel.Db.SetTodoDone(daily,true);panel.Refresh();

        panel.Invoke("ClearCompletedTodo");
        Assert.True(panel.Db.ListTodo().Single(x=>x.Id==daily).IsDone);
        Assert.Equal("每日事项明天自动恢复，不清除",Notice(panel));
        Assert.Equal(0,panel.Undo.Count);Assert.Equal(Visibility.Collapsed,panel.UndoButton.Visibility);

        var once=panel.IdAt(0);panel.Db.SetTodoDone(once,true);panel.Refresh();
        panel.Invoke("ClearCompletedTodo");
        Assert.DoesNotContain(panel.Db.ListTodo(),x=>x.Id==once);
        Assert.Contains(panel.Db.ListTodo(),x=>x.Id==daily);
        Assert.Equal("已清除 1 项，可撤销",Notice(panel));
        Assert.Equal(Visibility.Visible,panel.UndoButton.Visibility);
    });

    [Theory][InlineData(1d)][InlineData(1.5d)][InlineData(2d)]
    public Task DailyRowKeepsTheToolLineInsideTheDock(double scale)=>TodoTopTests.OnSta(panel=>
    {
        var id=panel.IdAt(1);panel.Db.UpdateTodoText(id,"女儿跳绳打卡，每天一百个，周末加练");
        panel.Db.SetTodoDaily(id,true);panel.Db.UpdateTodoStyle(id,true,true,TodoTextColor.Red);panel.Refresh();
        VisualTreeHelper.SetRootDpi(panel.Root,new DpiScale(scale,scale));panel.Layout();
        var row=panel.Index(id);
        panel.AssertRowLayout(row);
        Click(panel.Button(row,"更多"));panel.Layout();
        Assert.Equal(Visibility.Visible,panel.Tools(row).Visibility);
        panel.AssertRowLayout(row);
        Assert.Equal(TextTrimming.CharacterEllipsis,Text(panel,row).TextTrimming);

        // 与样式测试共用出图开关：设置后把渲染结果存成 PNG，供人工查看。
        var destination=Environment.GetEnvironmentVariable("GTOOLS_TODO_STYLE_PREVIEW_ROOT");
        if(string.IsNullOrWhiteSpace(destination))return;
        Directory.CreateDirectory(destination);
        var done=panel.IdAt(3);panel.Db.SetTodoDaily(done,true);panel.Db.SetTodoDone(done,true);
        panel.Settings.TodoVisibleRows=14;panel.Refresh();
        if(panel.Tools(panel.Index(id)).Visibility!=Visibility.Visible)Click(panel.Button(panel.Index(id),"更多"));
        panel.Scroll.ScrollToTop();panel.Layout();
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(panel.Root.ActualWidth*scale),
            (int)Math.Ceiling(panel.Root.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        bitmap.Render(panel.Root);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(destination,$"todo-daily-{scale*100:0}.png"));encoder.Save(file);
    });
}
