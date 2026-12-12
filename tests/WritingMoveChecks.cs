using System.Reflection;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class WritingMoveChecks
{
    // Use the real list geometry and route both phases through the production drop handler.
    public static DragDropEffects Drag(ListBox list, bool journal, Guid source, string target, double fraction,
        double? x = null, Action? inspect = null)
    {
        var row = list.Items.Cast<ListBoxItem>().Single(r => AName(r) == target);
        list.ScrollIntoView(row);
        Settle(list);
        var pos = row.TranslatePoint(new Point(82,row.ActualHeight * fraction),list);
        if (x.HasValue) pos.X = x.Value;
        var data = new DataObject("MySchedule.Writing." + (journal ? "Journal" : "Ideas"),source.ToString());
        var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
        DragDropEffects Raise(RoutedEvent action)
        {
            var e = (DragEventArgs)ctor.Invoke([data,DragDropKeyStates.LeftMouseButton,DragDropEffects.Move,list,pos]);
            e.RoutedEvent = action;
            list.RaiseEvent(e);
            return e.Effects;
        }
        Raise(DragDrop.PreviewDragOverEvent);
        inspect?.Invoke();
        var effects = Raise(DragDrop.PreviewDropEvent);
        Settle(list);
        return effects;
    }

    public static void Moves(Case c, bool journal)
    {
        var a=Guid.NewGuid(); var b=Guid.NewGuid(); var first=Guid.NewGuid(); var second=Guid.NewGuid();
        var loose=Guid.NewGuid(); var opposite=Guid.NewGuid();
        var collection=journal ? "Journal" : "Ideas";
        var seedFiles=new[]{new{Id=a,Name="첫 파일",Journal=journal,Open=true},new{Id=b,Name="둘째 파일",Journal=journal,Open=false}};
        object Article(Guid id, string title, Guid? file) => new {Id=id,Title=title,Body=title+" 본문",FileId=file,
            Date=Today,Project="",Tags=Array.Empty<string>()};
        var articles=new[]{Article(first,"기록 A",a),Article(second,"기록 B",a),Article(loose,"독립 기록",null)};
        var others=new[]{Article(opposite,"다른 탭",null)};
        c.Seed(new {Version=1,Files=seedFiles,Journal=journal?articles:others,Ideas=journal?others:articles,
            Orders=new Dictionary<string,Guid[]> {[(journal?"journal/":"ideas/")+a]=[second,first]}});
        c.Open(1024,710);
        ListBox OpenList()
        {
            RecordChecks.Tab(c,journal);
            return Id<ListBox>(RecordChecks.Workspace(c),"WritingList");
        }
        var list=OpenList();
        void Order(params string[] expected) => c.Check(Names(list).SequenceEqual(expected),"Tree order: "+string.Join(" / ",expected),string.Join(",",Names(list)));
        string? FileOf(string title)=>c.Row(collection,title)["FileId"]?.ToString();
        Border Indicator()=>All<Canvas>(RecordChecks.Workspace(c)).SelectMany(canvas=>canvas.Children.OfType<Border>()).Single();
        Order("첫 파일","기록 B","기록 A","둘째 파일","독립 기록");
        Choose(list,"기록 A");
        Drag(list,journal,first,"둘째 파일",.12,inspect:()=>c.Check(Indicator().IsVisible && Indicator().Height==2,"Insertion line on the top-level boundary"));
        Order("첫 파일","기록 B","기록 A","둘째 파일","독립 기록");
        c.Check(FileOf("기록 A") is null,"Drop before a file moves an article to root");
        Drag(list,journal,first,"둘째 파일",.5,inspect:()=>c.Check(Indicator().IsVisible && Indicator().Height>2,"Folder centre shows folder outline"));
        c.Check(FileOf("기록 A")==b.ToString(),"Drop into closed file records membership");
        Drag(list,journal,a,"둘째 파일",.5);
        Order("둘째 파일","기록 A","첫 파일","기록 B","독립 기록");
        Choose(list,"기록 B");
        Click(Button(list,"둘째 파일"));
        Order("둘째 파일","독립 기록");
        c.Check(Id<TextBlock>(RecordChecks.Workspace(c),"WritingDetailBody").Text=="기록 B 본문","Folding ancestor preserves the open article");
        c.Close();c.Open(1024,710);list=OpenList();
        Order("둘째 파일","독립 기록");
        Click(Button(list,"둘째 파일"));
        c.Check(c.Rows("Files").Single(f=>f["Id"]!.ToString()==a.ToString())["ParentId"]!.ToString()==b.ToString(),"Nested file parent survives restart");
        var before=File.ReadAllText(c.StorePath);
        c.Check(Drag(list,journal,b,"첫 파일",.5)==DragDropEffects.None && File.ReadAllText(c.StorePath)==before,"Descendant drop is rejected without writing");
        Drag(list,journal,loose,"기록 B",.1);
        c.Check(FileOf("독립 기록")==a.ToString(),"Article drops beside a nested article");
        Drag(list,journal,second,"독립 기록",.85,2);
        c.Check(FileOf("기록 B") is null,"Left gutter outdents to root");
        Order("둘째 파일","기록 A","첫 파일","독립 기록","기록 B");
        Drag(list,journal,a,"기록 B",.85);
        Order("둘째 파일","기록 A","기록 B","첫 파일","독립 기록");
        c.Check(FileOf("독립 기록")==a.ToString(),"Moving a file carries its children");
        Choose(list,"독립 기록");
        Dialog(c.Main,"WritingMoveDialog",()=>Invoke(Button(list,"기록 B 이동")),d=>{
            var picker=Id<ComboBox>(d,"WritingMoveLocation");
            picker.SelectedItem=picker.Items.Cast<ComboBoxItem>().Single(i=>Equals(i.Content,"첫 파일"));
            Click(Button(d,"이동"));
        });
        c.Check(Id<TextBlock>(RecordChecks.Workspace(c),"WritingDetailTitle").Text=="독립 기록","Moving another article preserves the current article");
        c.Close();c.Open(1024,710);list=OpenList();
        Order("둘째 파일","기록 A","첫 파일","독립 기록","기록 B");
        c.Check(FileOf("기록 B")==a.ToString() && c.Row(collection,"기록 B")["CreatedAt"] is null,"Picker move and legacy creation date survive restart");
        RecordChecks.Tab(c,!journal);
        c.Check(Names(Id<ListBox>(RecordChecks.Workspace(c),"WritingList")).SequenceEqual(new[]{"다른 탭"}),"Other tab remains independent");
    }
}
