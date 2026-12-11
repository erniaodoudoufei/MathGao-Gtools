using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Gtools.Core;

namespace Gtools.Tests;

[Collection(TodoUiTestCollection.Name)]
public sealed class TodoBoardTests
{
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static long[] VisibleIds(TodoTopTests.TodoPanel panel)=>panel.Rows.Children.OfType<Grid>().Select(x=>(long)x.Tag).ToArray();
    private static Button Header(TodoTopTests.TodoPanel panel,string color)=>panel.Rows.Children.OfType<Button>()
        .Single(b=>((string)b.ToolTip).Contains($"{color}组，",StringComparison.Ordinal));

    [Fact]
    public Task TodoHelpAppearsAboveItsControl()=>TodoTopTests.OnSta(panel=>
    {
        var id=panel.Db.AddTodo("合成绿色待办",TodoTextColor.Green);
        panel.Refresh();
        Click(Header(panel,"绿色"));
        var header=Header(panel,"绿色");
        Assert.Equal("展开绿色组，1项",header.ToolTip);
        Assert.Equal(PlacementMode.Top,ToolTipService.GetPlacement(header));
        Click(header);

        panel.Invoke("SelectNewTodoColor",TodoTextColor.Purple);
        var newColor=panel.Field<Button>("_newTodoColorButton");
        Assert.Equal("新建颜色：紫色",newColor.ToolTip);
        var row=panel.Index(id);
        FrameworkElement[] controls=[
            newColor,panel.Field<TextBox>("_todoInput"),panel.Field<TextBlock>("_todoCount"),
            panel.Field<TextBlock>("_todoCalendar"),panel.Field<Button>("_chevron"),
            panel.UndoButton,panel.Row(row).Children.OfType<TextBlock>().Single(),..panel.Buttons(row)
        ];
        Assert.All(controls,control=>Assert.Equal(PlacementMode.Top,ToolTipService.GetPlacement(control)));

        var palette=(Border)panel.Invoke("BuildTodoPalette",TodoTextColor.Purple,(Action<TodoTextColor>)(_=>{}))!;
        Assert.All(((UniformGrid)palette.Child).Children.OfType<Button>(),
            button=>Assert.Equal(PlacementMode.Top,ToolTipService.GetPlacement(button)));
        panel.Invoke("BeginTodoEdit",id);
        var editor=Assert.IsType<TextBox>(panel.Editor(panel.Index(id)));
        Assert.Equal(PlacementMode.Top,ToolTipService.GetPlacement(editor));
    });

    [Fact]
    public Task OneGroupCollapsesWithoutLosingItemsOrChangingCountsAndSavesItsState()=>TodoTopTests.OnSta(panel=>
    {
        var p1=panel.Db.AddTodo("合成紫甲",TodoTextColor.Purple);var p2=panel.Db.AddTodo("合成紫乙",TodoTextColor.Purple);
        var red=panel.Db.AddTodo("合成红色",TodoTextColor.Red);panel.Refresh();var before=panel.Db.ListTodo();
        Assert.Empty(panel.Row(panel.Index(red)).Children.OfType<Button>());
        Assert.Equal("收起紫色组，2项",Header(panel,"紫色").ToolTip);
        Click(Header(panel,"紫色"));Assert.DoesNotContain(p1,VisibleIds(panel));Assert.DoesNotContain(p2,VisibleIds(panel));
        Assert.Equal("展开紫色组，2项",Header(panel,"紫色").ToolTip);
        Assert.Equal("15项",panel.Field<TextBlock>("_todoCount").Text);Assert.Equal(before,panel.Db.ListTodo());
        var saved=panel.ReadSavedSettings();Assert.Equal(new[]{(int)TodoTextColor.Purple},saved.TodoCollapsedColorGroups);
        panel.Settings.TodoCollapsedColorGroups=[..saved.TodoCollapsedColorGroups,(int)TodoTextColor.Red,999];panel.Refresh();
        Assert.Contains(red,VisibleIds(panel));Assert.Single(panel.Rows.Children.OfType<Button>());
        Click(Header(panel,"紫色"));Assert.True(panel.Index(p2)<panel.Index(p1));
        Assert.Equal("收起紫色组，2项",Assert.Single(panel.Rows.Children.OfType<Button>()).ToolTip);
        Assert.Empty(panel.Settings.TodoCollapsedColorGroups);Assert.Equal(before,panel.Db.ListTodo());
    });

    [Fact]
    public Task ColorMenuCollapsesAndExpandsAllNonRedGroupsWithoutHidingCompleted()=>TodoTopTests.OnSta(panel=>
    {
        foreach(var item in panel.Db.ListTodo())panel.Db.UpdateTodoStyle(item.Id,false,false,TodoTextColor.Green);
        var done=panel.Db.ListTodo()[0].Id;panel.Db.SetTodoDone(done,true);
        var red=panel.Db.AddTodo("合成红色",TodoTextColor.Red);var blue=panel.Db.AddTodo("合成蓝色",TodoTextColor.Blue);
        panel.Refresh();var before=panel.Db.ListTodo();
        void UseMenu(string label)
        {
            var menu=(Border)panel.Invoke("BuildTodoColorMenu")!;
            Click(((StackPanel)menu.Child).Children.OfType<Button>().Single(b=>Equals(b.Content,label)));
        }
        UseMenu("收起所有非红色组");Assert.Equal(new[]{red,done},VisibleIds(panel));
        Assert.Equal(2,panel.Rows.Children.OfType<Button>().Count());
        Assert.Equal("展开蓝色组，1项",Header(panel,"蓝色").ToolTip);
        Assert.Equal("展开绿色组，11项",Header(panel,"绿色").ToolTip);
        Assert.Equal(4,panel.Settings.TodoCollapsedColorGroups.Length);
        UseMenu("展开所有非红色组");Assert.Contains(blue,VisibleIds(panel));
        Assert.Equal(2,panel.Rows.Children.OfType<Button>().Count());Assert.Equal(before,panel.Db.ListTodo());
    });

    [Fact]
    public Task AddAndActiveRecolorExpandOnlyTheirDestinationGroup()=>TodoTopTests.OnSta(panel=>
    {
        var purple=panel.Db.AddTodo("合成紫色",TodoTextColor.Purple);var blue=panel.Db.AddTodo("合成蓝色",TodoTextColor.Blue);
        var red=panel.Db.AddTodo("合成红色",TodoTextColor.Red);panel.Refresh();
        panel.Invoke("SetAllTodoGroupsCollapsed",true);
        panel.Invoke("SelectNewTodoColor",TodoTextColor.Purple);panel.Field<TextBox>("_todoInput").Text="合成新紫色";
        panel.Invoke("AddTodo");var created=panel.Db.ListTodo().Single(x=>x.Text=="合成新紫色");
        Assert.True(panel.Index(created.Id)<panel.Index(purple));Assert.DoesNotContain(blue,VisibleIds(panel));
        Click(panel.Button(panel.Index(red),"更多"));Click(panel.Swatch(panel.Index(red),TodoTextColor.Blue));
        Assert.True(panel.Index(red)<panel.Index(blue));Assert.Equal(Visibility.Visible,panel.Tools(panel.Index(red)).Visibility);
        Assert.DoesNotContain((int)TodoTextColor.Blue,panel.Settings.TodoCollapsedColorGroups);
        Assert.Contains((int)TodoTextColor.Orange,panel.Settings.TodoCollapsedColorGroups);
    });

    [Fact]
    public Task UncheckingUndoAndRecolorOfCompletedItemsDoNotOpenGroups()=>TodoTopTests.OnSta(panel=>
    {
        var blue=panel.Db.AddTodo("合成蓝色",TodoTextColor.Blue);var done=panel.Db.AddTodo("合成已完成",TodoTextColor.Red);
        panel.Db.SetTodoDone(done,true);panel.Refresh();Click(Header(panel,"蓝色"));
        Click(panel.Button(panel.Index(done),"更多"));Click(panel.Swatch(panel.Index(done),TodoTextColor.Blue));
        Assert.Equal("展开蓝色组，1项",Header(panel,"蓝色").ToolTip);Assert.True(panel.ItemAt(panel.Index(done)).IsDone);
        Click(panel.Button(panel.Index(done),"删除"));Click(panel.UndoButton);
        Assert.Equal("展开蓝色组，1项",Header(panel,"蓝色").ToolTip);
        panel.Row(panel.Index(done)).Children.OfType<CheckBox>().Single().IsChecked=false;
        Assert.Equal("展开蓝色组，2项",Header(panel,"蓝色").ToolTip);Assert.DoesNotContain(done,VisibleIds(panel));
    });

    [Theory][InlineData(false,true)][InlineData(true,true)][InlineData(false,false)][InlineData(true,false)]
    public Task DragOntoHeaderMovesTheWholeGroupWithoutTogglingIt(bool after,bool collapsed)=>TodoTopTests.OnSta(panel=>
    {
        var green1=panel.Db.AddTodo("合成绿甲",TodoTextColor.Green);var green2=panel.Db.AddTodo("合成绿乙",TodoTextColor.Green);
        var purple=panel.Db.AddTodo("合成紫色",TodoTextColor.Purple);
        panel.Settings.TodoColorGroupOrder=after?[(int)TodoTextColor.Green,(int)TodoTextColor.Purple]:[(int)TodoTextColor.Purple,(int)TodoTextColor.Green];
        panel.Settings.TodoVisibleRows=20;panel.Refresh();if(collapsed)Click(Header(panel,"紫色"));panel.Layout();
        var before=panel.Db.ListTodo();var source=before.Single(x=>x.Id==green1);
        SetDragField(panel,"_todoDragging",source);
        var summary=Header(panel,"紫色");var middle=summary.TranslatePoint(new Point(40,10),panel.Scroll);
        Assert.Equal(TodoDropKind.Group,panel.Invoke("DrawTodoDragPreview",middle));
        var target=((TodoItem Item,bool After))panel.Invoke("TodoTarget",middle)!;
        Assert.Equal(purple,target.Item.Id);Assert.True((bool)panel.Invoke("ApplyTodoDropById",source,target.Item,target.After)!);
        panel.Invoke("ClearTodoDragPreview");panel.Layout();
        var summaryIndex=panel.Rows.Children.IndexOf(Header(panel,"紫色"));
        var greenIndex=panel.Rows.Children.IndexOf(panel.Row(panel.Index(green2)));
        Assert.Equal(after,greenIndex>summaryIndex);Assert.True(panel.Index(green2)<panel.Index(green1));
        Assert.Equal(!collapsed,VisibleIds(panel).Contains(purple));Assert.Equal(before,panel.Db.ListTodo());
        Assert.Equal(collapsed,panel.ReadSavedSettings().TodoCollapsedColorGroups.Contains((int)TodoTextColor.Purple));
    });

    [Theory]
    [InlineData(1d,MonitorTheme.Light)][InlineData(1.25d,MonitorTheme.Light)][InlineData(1.5d,MonitorTheme.Light)][InlineData(2d,MonitorTheme.Light)]
    [InlineData(1d,MonitorTheme.Dark)][InlineData(1.25d,MonitorTheme.Dark)][InlineData(1.5d,MonitorTheme.Dark)][InlineData(2d,MonitorTheme.Dark)]
    public Task BothHeaderStatesHaveFullWidthHitTargetsSeparateFromCheckbox(double scale,MonitorTheme theme)=>TodoTopTests.OnSta(panel=>
    {
        foreach(var item in panel.Db.ListTodo())panel.Db.UpdateTodoStyle(item.Id,false,false,TodoTextColor.Purple);
        panel.Refresh();
        VisualTreeHelper.SetRootDpi(panel.Root,new DpiScale(scale,scale));panel.Layout();
        var row=panel.Row(0);var height=row.ActualHeight;
        var openHeader=Header(panel,"紫色");var check=row.Children.OfType<CheckBox>().Single();
        Assert.Empty(row.Children.OfType<Button>());
        void AssertHit(FrameworkElement target,Point point)
        {
            var parentPoint=target.TranslatePoint(point,panel.Root);
            DependencyObject? hit=null;
            // The detached fixture sees inactive template visuals in a raw hit test. Ignore the hidden scrollbar.
            VisualTreeHelper.HitTest(panel.Root,
                obj=>obj is System.Windows.Controls.Primitives.ScrollBar&&panel.Scroll.ComputedVerticalScrollBarVisibility!=Visibility.Visible
                    ?HitTestFilterBehavior.ContinueSkipSelfAndChildren:HitTestFilterBehavior.Continue,
                result=>{hit=result.VisualHit;return HitTestResultBehavior.Stop;},new PointHitTestParameters(parentPoint));
            while(hit is not null&&!ReferenceEquals(hit,target))hit=VisualTreeHelper.GetParent(hit);
            Assert.Same(target,hit);
        }
        void AssertFullWidth(Button header)
        {
            AssertHit(header,new Point(9,10));
            AssertHit(header,new Point(header.ActualWidth-8,10));
        }
        AssertFullWidth(openHeader);AssertHit(check,new Point(check.ActualWidth/2,check.ActualHeight/2));
        Click(openHeader);panel.Layout();panel.Drain();panel.Layout();var summary=Header(panel,"紫色");
        Assert.True(Math.Abs(height-summary.ActualHeight)<=1);Assert.Equal(262,panel.Root.ActualWidth);
        AssertFullWidth(summary);
        Click(summary);panel.Layout();Assert.Equal(height,panel.Row(0).ActualHeight);Assert.False(panel.ItemAt(0).IsDone);
    },theme);

    [Fact]
    public void ColorPreferenceNormalizesMissingDuplicateAndUnknownValues()
    {
        Assert.Equal(new[]{TodoTextColor.Red,TodoTextColor.Blue,TodoTextColor.Green,TodoTextColor.Orange,TodoTextColor.Purple},
            TodoBoardOrder.Groups([0,4,4,999,1,3],[]));
        Assert.Equal(new[]{TodoTextColor.Blue},TodoBoardOrder.CollapsedGroups([0,1,4,999]));
        foreach(var missing in new int?[]{null,0,99})Assert.Equal(TodoTextColor.Red,TodoBoardOrder.ResolveNewColor(missing));
    }

    [Fact]
    public Task InitialGroupsFollowOldOrderAndRememberEmptyColors()=>TodoTopTests.OnSta(panel=>
    {
        var old=panel.Db.ListTodo();
        foreach(var item in old)panel.Db.UpdateTodoStyle(item.Id,false,false,TodoTextColor.Blue);
        panel.Db.UpdateTodoStyle(old[0].Id,true,false,TodoTextColor.Green);
        panel.Db.UpdateTodoStyle(old[1].Id,false,true,TodoTextColor.Purple);
        panel.Db.UpdateTodoStyle(old[4].Id,false,false,TodoTextColor.Red);
        panel.Db.UpdateTodoStyle(old[7].Id,false,false,TodoTextColor.Green);
        panel.Settings.TodoColorGroupOrder=null;panel.Refresh();
        Assert.Equal(new[]{old[4].Id,old[0].Id,old[7].Id,old[1].Id},VisibleIds(panel).Take(4));
        var order=panel.Settings.TodoColorGroupOrder!.ToArray();Assert.Equal(5,order.Length);
        panel.Invoke("MoveTodoGroupBy",TodoTextColor.Orange,-1);
        Assert.NotEqual(order,panel.Settings.TodoColorGroupOrder);
        var saved=panel.ReadSavedSettings();
        Assert.Equal(panel.Settings.TodoColorGroupOrder,saved.TodoColorGroupOrder);
        var orange=panel.Db.AddTodo("橙色组的新任务",TodoTextColor.Orange);panel.Refresh();
        Assert.Equal(saved.TodoColorGroupOrder,panel.Settings.TodoColorGroupOrder);
        Assert.Contains(orange,VisibleIds(panel));
    });

    [Fact]
    public Task NewItemRemembersOnlySuccessfullyUsedColorAndReopensWithIt()=>TodoTopTests.OnSta(panel=>
    {
        var old=panel.Db.AddTodo("红色旧任务",TodoTextColor.Red);panel.Refresh();
        var input=panel.Field<TextBox>("_todoInput");
        Assert.Equal(TodoTextColor.Red,panel.Field<TodoTextColor>("_newTodoColor"));
        panel.Invoke("SelectNewTodoColor",TodoTextColor.Purple);panel.Invoke("AddTodo");
        Assert.Null(panel.Settings.TodoLastAddedColor);
        input.Text="  紫色新任务  ";TodoTopTests.TodoPanel.Press(input,System.Windows.Input.Key.Enter);
        Assert.Equal(TodoTextColor.Purple,panel.Field<TodoTextColor>("_newTodoColor"));Assert.Empty(input.Text);
        var first=panel.Db.ListTodo().Single(x=>x.Text=="紫色新任务");
        Assert.Equal(TodoTextColor.Purple,first.TextColor);Assert.False(first.IsBold);
        input.Text="继续紫色";panel.Invoke("AddTodo");
        Assert.Equal(TodoTextColor.Purple,panel.Db.ListTodo().Single(x=>x.Text=="继续紫色").TextColor);
        Click(panel.Button(panel.Index(old),"更多"));Click(panel.Swatch(panel.Index(old),TodoTextColor.Green));
        panel.Invoke("SelectNewTodoColor",TodoTextColor.Blue);
        Assert.True(SpinWait.SpinUntil(()=>panel.ReopenSettings().Current.TodoLastAddedColor==(int)TodoTextColor.Purple,
            TimeSpan.FromSeconds(3)));
        var store=panel.ReopenSettings();
        var reopened=new Gtools.App.FloatingDockWindow(store.Current,store,panel.Db);
        try
        {
            var button=(Button)typeof(Gtools.App.FloatingDockWindow).GetField("_newTodoColorButton",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(reopened)!;
            Assert.Equal("新建颜色：紫色",button.ToolTip);
        }
        finally{reopened.Close();}
    });

    [Fact]
    public Task FailedInsertKeepsThePreviousColorAndTheDraft()=>TodoTopTests.OnSta(panel=>
    {
        var input=panel.Field<TextBox>("_todoInput");
        input.Text="保存红色";panel.Invoke("AddTodo");
        using(var connection=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={panel.File};Pooling=False"))
        {
            connection.Open();using var command=connection.CreateCommand();
            command.CommandText="CREATE TRIGGER reject_todo BEFORE INSERT ON todo_items BEGIN SELECT RAISE(ABORT,'test'); END;";
            command.ExecuteNonQuery();
        }
        var before=panel.Db.ListTodo();
        panel.Invoke("SelectNewTodoColor",TodoTextColor.Green);
        input.Text="未保存的绿色任务";panel.Invoke("AddTodo");
        Assert.Equal(before,panel.Db.ListTodo());
        Assert.Equal((int)TodoTextColor.Red,panel.Settings.TodoLastAddedColor);
        Assert.Equal("未保存的绿色任务",input.Text);
    });

    [Fact]
    public Task AcrossColorsMovesOnlyTheGroupAndRedRemainsLocked()=>TodoTopTests.OnSta(panel=>
    {
        var red=panel.Db.AddTodo("红色",TodoTextColor.Red);var p1=panel.Db.AddTodo("紫色1",TodoTextColor.Purple);
        var p2=panel.Db.AddTodo("紫色2",TodoTextColor.Purple);var green=panel.Db.AddTodo("绿色",TodoTextColor.Green);panel.Refresh();
        var before=panel.Db.ListTodo();
        Assert.False(panel.Drop(red,green,true));Assert.False(panel.Drop(green,red,false));
        Assert.True(panel.Drop(p1,green,true));Assert.Equal(before,panel.Db.ListTodo());
        Assert.Equal(red,panel.IdAt(0));Assert.True(panel.Index(p2)<panel.Index(p1));Assert.True(panel.Index(p1)<panel.Index(green));
        Assert.True(panel.Drop(p2,green,false));Assert.True(panel.Index(green)<panel.Index(p2));
        Assert.True(panel.Index(p2)<panel.Index(p1));Assert.Equal(before,panel.Db.ListTodo());
        var saved=panel.ReadSavedSettings();
        Assert.Equal(VisibleIds(panel),TodoBoardOrder.Display(new LocalDatabase(panel.File).ListTodo(),TodoBoardOrder.Groups(saved.TodoColorGroupOrder,before)).Select(x=>x.Id));
    });

    [Fact]
    public Task CompleteUncompleteAndUndoPreserveStyleAndGroupOrder()=>TodoTopTests.OnSta(panel=>
    {
        var red=panel.Db.AddTodo("红色",TodoTextColor.Red);var green=panel.Db.AddTodo("绿色",TodoTextColor.Green);
        panel.Db.UpdateTodoStyle(red,true,true,TodoTextColor.Red);panel.Refresh();var before=VisibleIds(panel);
        panel.Row(panel.Index(green)).Children.OfType<CheckBox>().Single().IsChecked=true;
        panel.Row(panel.Index(red)).Children.OfType<CheckBox>().Single().IsChecked=true;
        Assert.Equal(new[]{green,red},VisibleIds(panel).TakeLast(2));
        Assert.Equal(TodoTextColor.Red,panel.ItemAt(panel.Index(red)).TextColor);Assert.True(panel.ItemAt(panel.Index(red)).IsBold);
        Assert.DoesNotContain(panel.Buttons(panel.Index(red)),b=>Equals(b.ToolTip,"一键置顶"));
        Assert.False(panel.Drop(red,before[1],false));Assert.False(panel.Drop(before[1],red,true));
        panel.Invoke("ClearCompletedTodo");Click(panel.UndoButton);
        Assert.Equal(new[]{green,red},VisibleIds(panel).TakeLast(2));
        panel.Row(panel.Index(green)).Children.OfType<CheckBox>().Single().IsChecked=false;
        panel.Row(panel.Index(red)).Children.OfType<CheckBox>().Single().IsChecked=false;
        Assert.Equal(before,VisibleIds(panel));Assert.True(panel.ItemAt(0).IsItalic);
    });

    [Fact]
    public Task RecolorOnlyMovesOneItemAndStaleDropDoesNotWrite()=>TodoTopTests.OnSta(panel=>
    {
        var source=panel.ItemAt(0);var target=panel.ItemAt(1);
        panel.Db.UpdateTodoStyle(source.Id,false,false,TodoTextColor.Blue);
        source=panel.Db.ListTodo().Single(x=>x.Id==source.Id);
        var red=panel.Db.AddTodo("旧红",TodoTextColor.Red);panel.Refresh();
        Click(panel.Button(panel.Index(source.Id),"更多"));
        Click(panel.Swatch(panel.Index(source.Id),TodoTextColor.Red));
        Assert.Equal(new[]{source.Id,red},VisibleIds(panel).Take(2));
        Assert.Equal(Visibility.Visible,panel.Tools(panel.Index(source.Id)).Visibility);
        Assert.False(panel.Field<System.Windows.Controls.Primitives.Popup>("_todoColorPopup").IsOpen);
        var after=panel.Db.ListTodo();Assert.Equal(target,after.Single(x=>x.Id==target.Id));
        Assert.False((bool)panel.Invoke("ApplyTodoDropById",source,target,true)!);Assert.Equal(after,panel.Db.ListTodo());
    });

    [Fact]
    public Task DragAtViewportEdgesScrollsBothWaysWithoutCommitting()=>TodoTopTests.OnSta(panel=>
    {
        panel.Scroll.ScrollToTop();panel.Layout();var items=panel.Db.ListTodo();
        SetDragField(panel,"_todoDragging",items[0]);
        var viewport=(Rect)panel.Invoke("TodoViewport")!;
        SetDragField(panel,"_todoDragPoint",new Point(viewport.Left+20,viewport.Bottom-1));
        panel.Invoke("ScrollTodoDrag");panel.Drain();panel.Layout();var down=panel.Scroll.VerticalOffset;Assert.True(down>0);
        SetDragField(panel,"_todoDragPoint",new Point(viewport.Left+20,viewport.Top+1));
        panel.Invoke("ScrollTodoDrag");panel.Drain();panel.Layout();Assert.True(panel.Scroll.VerticalOffset<down);
        panel.Field<System.Windows.Threading.DispatcherTimer>("_todoDragScroll").Start();
        panel.Invoke("ClearTodoDragPreview");Assert.False(panel.Field<System.Windows.Threading.DispatcherTimer>("_todoDragScroll").IsEnabled);
        Assert.Equal(items,panel.Db.ListTodo());
    });

    private static void SetDragField(TodoTopTests.TodoPanel panel,string name,object value)=>
        typeof(Gtools.App.FloatingDockWindow).GetField(name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(panel.Window,value);

    [Theory]
    [InlineData(1d,MonitorTheme.Light)][InlineData(1.25d,MonitorTheme.Light)][InlineData(1.5d,MonitorTheme.Light)][InlineData(2d,MonitorTheme.Light)]
    [InlineData(1d,MonitorTheme.Dark)][InlineData(1.25d,MonitorTheme.Dark)][InlineData(1.5d,MonitorTheme.Dark)][InlineData(2d,MonitorTheme.Dark)]
    public Task GroupedLayoutAndDragPreviewKeepTheDockCompact(double scale,MonitorTheme theme)=>TodoTopTests.OnSta(panel=>
    {
        var source=panel.Db.AddTodo("紫色任务",TodoTextColor.Purple);var target=panel.Db.AddTodo("绿色任务",TodoTextColor.Green);
        VisualTreeHelper.SetRootDpi(panel.Root,new DpiScale(scale,scale));panel.Refresh();panel.Scroll.ScrollToBottom();panel.Layout();
        var entry=panel.Field<TextBox>("_todoInput");var button=panel.Field<Button>("_newTodoColorButton");
        Assert.True(entry.TranslatePoint(new Point(entry.ActualWidth,0),panel.Root).X<=button.TranslatePoint(new Point(),panel.Root).X);
        Assert.True(button.TranslatePoint(new Point(button.ActualWidth,0),panel.Root).X<=262);
        Assert.Equal(panel.Db.ListTodo().Count,VisibleIds(panel).Length);Assert.Equal(24*panel.Settings.TodoVisibleRows,panel.Scroll.MaxHeight);
        var before=panel.Db.ListTodo();var groups=panel.Settings.TodoColorGroupOrder!.ToArray();
        SetDragField(panel,"_todoDragging",before.Single(x=>x.Id==source));
        var targetPoint=panel.Row(panel.Index(target)).TranslatePoint(new Point(40,10),panel.Scroll);
        Assert.Equal(TodoDropKind.Group,panel.Invoke("DrawTodoDragPreview",targetPoint));
        Assert.Equal(Visibility.Visible,panel.Field<TextBlock>("_todoDropHint").Visibility);
        Assert.False(panel.Field<Canvas>("_todoDragOverlay").IsHitTestVisible);
        panel.Invoke("ClearTodoDragPreview");Assert.Equal(Visibility.Collapsed,panel.Field<Canvas>("_todoDragOverlay").Visibility);
        Assert.Equal(before,panel.Db.ListTodo());Assert.Equal(groups,panel.Settings.TodoColorGroupOrder);
    },theme);
}
