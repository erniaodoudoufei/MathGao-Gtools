using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Gtools.Core;

namespace Gtools.Tests;

[Collection(TodoUiTestCollection.Name)]
public sealed class TodoStyleUiTests
{
    private static TextBlock Text(TodoTopTests.TodoPanel panel,int row)=>panel.Row(row).Children.OfType<TextBlock>().Single();
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Color(TodoTopTests.TodoPanel panel,int row,TodoTextColor color)
    {
        if(panel.Tools(row).Visibility!=Visibility.Visible)Click(panel.Button(row,"更多"));
        Click(panel.Swatch(row,color));
    }

    [Fact]
    public Task TogglesComposeResetPreserveScrollAndWorkWhilePositionIsLocked()=>TodoTopTests.OnSta(panel=>
    {
        panel.Settings.MonitorLocked=true;panel.Scroll.ScrollToBottom();panel.Layout();var offset=panel.Scroll.VerticalOffset;
        var before=panel.Db.ListTodo();Click(panel.Button(10,"加粗"));Click(panel.Button(10,"倾斜"));panel.Layout();
        Assert.Equal(before[10] with{IsBold=true,IsItalic=true},panel.Db.ListTodo()[10]);
        Assert.Equal(FontWeights.Bold,Text(panel,10).FontWeight);Assert.Equal(FontStyles.Italic,Text(panel,10).FontStyle);
        Assert.Equal(true,panel.Button(10,"加粗").Tag);Assert.Equal(true,panel.Button(10,"倾斜").Tag);
        Assert.Equal(offset,panel.Scroll.VerticalOffset);Assert.Equal(0,panel.Undo.Count);
        Click(panel.Button(10,"加粗"));Click(panel.Button(10,"倾斜"));
        Assert.Equal(before,panel.Db.ListTodo());Assert.Equal(false,panel.Button(10,"加粗").Tag);
        Assert.Equal(338,panel.Settings.MonitorLeft);Assert.Equal(500,panel.Settings.MonitorTop);
    });

    [Theory][InlineData(MonitorTheme.Light)][InlineData(MonitorTheme.Dark)]
    public Task PaletteAppliesEveryColorAndCompletedTextKeepsStyle(MonitorTheme theme)=>TodoTopTests.OnSta(panel=>
    {
        var id=panel.IdAt(1);panel.Db.SetTodoDone(id,true);panel.Refresh();var row=panel.Index(id);
        Click(panel.Button(row,"加粗"));Click(panel.Button(row,"倾斜"));
        var palette=Enum.GetValues<TodoTextColor>().Where(TodoBoardOrder.IsPaletteColor).ToArray();
        var distinct=new HashSet<System.Windows.Media.Color>();
        foreach(var color in palette)
        {
            Color(panel,row,color);var item=panel.ItemAt(row);var text=Text(panel,row);
            Assert.Equal(color,item.TextColor);Assert.True(item.IsBold);Assert.True(item.IsItalic);
            Assert.Equal(.65,text.Opacity);Assert.Equal(TextDecorations.Strikethrough,text.TextDecorations);
            Assert.Equal(FontWeights.Bold,text.FontWeight);Assert.Equal(FontStyles.Italic,text.FontStyle);
            var brush=(SolidColorBrush)text.Foreground;distinct.Add(brush.Color);
            Assert.Equal(brush.Color,((SolidColorBrush)panel.Swatch(row,color).Foreground).Color);
            var buttons=panel.Swatches(row);
            Assert.Equal(palette,buttons.Select(x=>(TodoTextColor)x.Tag));
            Assert.Same(panel.Swatch(row,color),Assert.Single(buttons.Where(x=>x.BorderThickness==new Thickness(1))));
            Assert.Equal(Visibility.Visible,panel.Tools(row).Visibility);Assert.False(panel.Field<Popup>("_todoColorPopup").IsOpen);
        }
        Assert.Equal(5,distinct.Count);
        var check=panel.Row(row).Children.OfType<CheckBox>().Single();check.IsChecked=false;
        row=panel.Index(id);Assert.Equal(1,Text(panel,row).Opacity);Assert.Null(Text(panel,row).TextDecorations);
        Assert.True(panel.ItemAt(row).IsBold);Assert.True(panel.ItemAt(row).IsItalic);
    },theme);

    [Fact]
    public Task ClickingCurrentInlineColorLeavesTheRowAndOrderIntact()=>TodoTopTests.OnSta(panel=>
    {
        var id=panel.IdAt(2);Click(panel.Button(2,"更多"));
        Click(panel.Swatch(2,TodoTextColor.Purple));var row=panel.Index(id);
        var before=panel.Db.ListTodo();var visual=panel.Row(row);var selected=panel.Swatch(row,TodoTextColor.Purple);
        Assert.Equal(new Thickness(1),selected.BorderThickness);
        Click(selected);
        Assert.Equal(before,panel.Db.ListTodo());Assert.Same(visual,panel.Row(row));
        Assert.Equal(Visibility.Visible,panel.Tools(row).Visibility);Assert.False(panel.Field<Popup>("_todoColorPopup").IsOpen);
    });

    [Fact]
    public Task StyledItemSupportsTopMoveDeleteUndoAndRestart()=>TodoTopTests.OnSta(panel=>
    {
        var id=panel.IdAt(5);var peer=panel.Db.AddTodo("合成紫色",TodoTextColor.Purple);panel.Refresh();
        Click(panel.Button(panel.Index(id),"加粗"));Click(panel.Button(panel.Index(id),"倾斜"));Color(panel,panel.Index(id),TodoTextColor.Purple);
        var target=panel.ItemAt(panel.Index(id));Assert.True(panel.Drop(id,peer,true));
        Click(panel.Button(panel.Index(id),"一键置顶"));Assert.True(panel.Index(id)<panel.Index(peer));
        var moved=panel.ItemAt(panel.Index(id));Assert.Equal(target with{SortOrder=moved.SortOrder},moved);
        Click(panel.Button(panel.Index(id),"删除"));Click(panel.UndoButton);Assert.Equal(moved,panel.ItemAt(panel.Index(id)));
        var reopened=new LocalDatabase(panel.File);reopened.Initialize();Assert.Equal(moved,reopened.ListTodo().Single(x=>x.Id==id));
        Assert.Equal(FontWeights.Bold,Text(panel,panel.Index(id)).FontWeight);Assert.Equal(FontStyles.Italic,Text(panel,panel.Index(id)).FontStyle);
    });

    [Fact]
    public Task OldStyleButtonReadsLatestStateAndDeletedItemCannotChangeOthers()=>TodoTopTests.OnSta(panel=>
    {
        var oldBold=panel.Button(3,"加粗");var id=panel.Db.ListTodo()[3].Id;
        panel.Db.UpdateTodoStyle(id,false,true,TodoTextColor.Green);Click(oldBold);
        Assert.Equal(TodoTextColor.Green,panel.Db.ListTodo()[3].TextColor);Assert.True(panel.Db.ListTodo()[3].IsItalic);
        Assert.True(panel.Db.ListTodo()[3].IsBold);Click(oldBold);Assert.False(panel.Db.ListTodo()[3].IsBold);
        panel.Db.DeleteTodo(id);var before=panel.Db.ListTodo();Click(oldBold);Assert.Equal(before,panel.Db.ListTodo());
    });

    [Theory]
    [InlineData(1d,MonitorTheme.Light)][InlineData(1.25d,MonitorTheme.Light)][InlineData(1.5d,MonitorTheme.Light)][InlineData(2d,MonitorTheme.Light)]
    [InlineData(1d,MonitorTheme.Dark)][InlineData(1.25d,MonitorTheme.Dark)][InlineData(1.5d,MonitorTheme.Dark)][InlineData(2d,MonitorTheme.Dark)]
    public Task StyledRowsToolLineAndPaletteHaveReadableNonOverlappingDpiLayout(double scale,MonitorTheme theme)=>TodoTopTests.OnSta(panel=>
    {
        var colors=Enum.GetValues<TodoTextColor>().Where(TodoBoardOrder.IsPaletteColor).ToArray();
        var items=panel.Db.ListTodo();
        for(var i=0;i<items.Count;i++)panel.Db.UpdateTodoStyle(items[i].Id,i%2==0,i%3==0,colors[i%colors.Length]);
        panel.Settings.TodoVisibleRows=12;panel.Refresh();VisualTreeHelper.SetRootDpi(panel.Root,new DpiScale(scale,scale));panel.Layout();
        for(var rowIndex=0;rowIndex<items.Count;rowIndex++)
        {
            // Collapsed by default: the styled text gets the whole row (previously ~100px beside seven buttons).
            Assert.Equal(11,panel.Buttons(rowIndex).Length);Assert.True(Text(panel,rowIndex).ActualWidth>=180);
            panel.AssertRowLayout(rowIndex);
            Click(panel.Button(rowIndex,"更多"));panel.Layout();
            Assert.Equal(Visibility.Visible,panel.Tools(rowIndex).Visibility);Assert.True(Text(panel,rowIndex).ActualWidth>=120);
            panel.AssertRowLayout(rowIndex);
            Assert.DoesNotContain(panel.Swatches(rowIndex),button=>Equals(button.Tag,TodoTextColor.Default));
            Assert.Equal(17,panel.Tools(rowIndex).ActualHeight);
        }
        Click(panel.Button(0,"更多"));panel.Scroll.ScrollToTop();panel.Layout();
        foreach(var swatch in panel.Swatches(0))
        {
            var point=swatch.TranslatePoint(new Point(swatch.ActualWidth/2,swatch.ActualHeight/2),panel.Root);
            var hit=VisualTreeHelper.HitTest(panel.Root,point)?.VisualHit;
            while(hit is not null&&!ReferenceEquals(hit,swatch))hit=VisualTreeHelper.GetParent(hit);
            Assert.Same(swatch,hit);
        }
        var destination=Environment.GetEnvironmentVariable("GTOOLS_TODO_STYLE_PREVIEW_ROOT");
        if(string.IsNullOrWhiteSpace(destination))return;
        Directory.CreateDirectory(destination);
        void Save(FrameworkElement visual,string name)
        {
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth*scale),(int)Math.Ceiling(visual.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(destination,$"{name}-{theme}-{scale*100:0}.png"));encoder.Save(file);
        }
        Save(panel.Root,"todo-inline-colors");
    },theme);
}
