using System.Reflection;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class PaletteOrderChecks
{
    private static void Drop(FrameworkElement root,string group,Guid id,int target)
    {
        var targetGrip=Visible<TextBlock>(root).Where(e=>AName(e)=="순서 변경").ElementAt(target);
        var row=(DockPanel)targetGrip.Parent;
        var ctor=typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic|BindingFlags.Instance).Single();
        var e=(DragEventArgs)ctor.Invoke([new DataObject("MySchedule.Sort."+group,id.ToString()),DragDropKeyStates.LeftMouseButton,DragDropEffects.Move,row,new Point(2,1)]);
        e.RoutedEvent=DragDrop.PreviewDropEvent;row.RaiseEvent(e);Settle(root);
    }
    public static void Agenda(Case c)
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var x=Guid.NewGuid();var y=Guid.NewGuid();
        object Item(Guid id,string title,int hour)=>new {Id=id,Title=title,ScheduledOn=Today,CreatedOn=Today,CreatedAt=DateTimeOffset.Now.AddHours(hour),IsPriority=true,Subtasks=Array.Empty<object>()};
        c.Seed(new {Version=1,Schedule=new[]{Item(a,"첫 일정",-2),Item(b,"둘째 일정",-1)},Wishes=new[]{new{Id=x,Title="희망 A",Body="",IsDone=false},new{Id=y,Title="희망 B",Body="",IsDone=false}}});
        c.Open(1024,710);
        void Day(Action<Window> check)=>Dialog(c.Main,"DayWindow",()=>Invoke(Button(CalendarChecks.Cell(c.Main,Today),"첫 일정")),check);
        Day(w=>{
            c.Check(!Button(w,"최근 사용 색").IsEnabled,"Recent color starts empty");
            Click(Button(w,"빨강"));Click(Button(w,"닫기"));
        });
        Day(w=>{
            Dialog(w,"ScheduleEditor",()=>Invoke(Button(w,"첫 일정")),edit=>{
                Click(Button(edit,"파랑"));Click(Button(edit,"취소"));
            });
            c.Check((string?)c.Data["RecentColor"]=="#DC5555","Cancel retains previous confirmed color");
            Dialog(w,"ScheduleEditor",()=>Invoke(Button(w,"첫 일정")),edit=>{
                Dialog(edit,"CustomColorDialog",()=>Invoke(Button(edit,"사용자 지정 색")),picker=>{
                    var sliders=Visible<Slider>(picker).ToArray();sliders[0].Value=5;sliders[1].Value=102;sliders[2].Value=255;
                    Click(Button(picker,"선택"));
                });
                Click(Button(edit,"저장"));
            });
            c.Check((string?)c.Row("Schedule","첫 일정")["TitleColor"]=="#0566FF"&&(string?)c.Data["RecentColor"]=="#0566FF"&&
                (string?)c.Data["DayColors"]![Iso(Today)]=="#DC5555","Custom title color and one shared recent color are independent of date background");
            Drop(w,"day-"+Iso(Today),b,0);
        });
        Dialog(c.Main,"PriorityWindow",()=>Invoke(Named<Button>(c.Main,"PriorityOpen")),w=>{
            c.Check(Visible<TextBlock>(w).Where(t=>t.Text.EndsWith("일정")).First().Text=="첫 일정","Priority is independent of calendar order");
            Drop(w,"priority",b,0);
        });
        Dialog(c.Main,"WishesWindow",()=>Invoke(Named<Button>(c.Main,"WishesOpen")),w=>Drop(w,"wishes",x,0));
        c.Close();c.Open(1024,710);
        c.Check(Visible<TextBlock>(CalendarChecks.Cell(c.Main,Today)).First(t=>t.Text.EndsWith("일정")).Text=="둘째 일정","Day order restored");
        c.Check(Visible<TextBlock>(Named(c.Main,"PriorityPreview")).First().Text=="둘째 일정","Priority order restored");
        c.Check(Visible<TextBlock>(Named(c.Main,"WishesPreview")).First().Text=="희망 A","Wish order restored");
    }
    public static void Trees(Case c)
    {
        c.Open(1024,710);
        foreach(bool journal in new[]{true,false})
        {
            RecordChecks.Tab(c,journal);
            var root=RecordChecks.Workspace(c);
            Dialog(c.Main,"CreateFileDialog",()=>Invoke(Id<Button>(root,"WritingNewFile")),d=>{
                Enter(d,"파일 이름","프로젝트"); Click(Button(d,"만들기"));
            });
            foreach(string title in new[]{"초안","검토"})
                RecordChecks.Edit(c,true,e=>{RecordChecks.Field(e,"Title",title);RecordChecks.Commit(e);});
            var list=Id<ListBox>(root,"WritingList");
            var row=list.Items.Cast<ListBoxItem>().Last();
            var moved=c.Row(journal?"Journal":"Ideas",AName(row));
            WritingMoveChecks.Drag(list,journal,Guid.Parse(moved["Id"]!.ToString()),AName((ListBoxItem)list.Items[1]),.12);
            c.Check(AName(list.Items.Cast<ListBoxItem>().ElementAt(1))==AName(row),"Writing order changes inside its file");
            Choose(list,"검토");
            Click(Id<Button>(root,"WritingFile"));c.Check(list.Items.Count==1,"Collapsed file hides children");
            c.Check(Id<TextBlock>(root,"WritingDetailTitle").Text=="검토","Folding preserves the article being read");
            c.Close();c.Open(1024,710);RecordChecks.Tab(c,journal);root=RecordChecks.Workspace(c);list=Id<ListBox>(root,"WritingList");
            c.Check(list.Items.Count==1,"Fold survives restart");Click(Id<Button>(root,"WritingFile"));
            c.Check(AName(list.Items.Cast<ListBoxItem>().ElementAt(1))==AName(row),"Order inside the file survives restart");
            Choose(list,"초안");
            RecordChecks.Edit(c,false,e=>{Id<ComboBox>(e,"WritingFileChoice").SelectedIndex=0;RecordChecks.Commit(e);});
            c.Check(c.Row(journal?"Journal":"Ideas","초안")["FileId"] is null,"Moving a record out preserves the record");
            Choose(list, "검토");
            Click(Id<Button>(root, "WritingFile"));
            Dialog(c.Main, "DeleteWritingDialog", () => Invoke(Id<Button>(root, "WritingDelete")),
                d => Click(Button(d, "삭제")));
            c.Check(c.Rows(journal ? "Journal" : "Ideas").Select(entry => (string?)entry["Title"]).SequenceEqual(new[] { "초안" }),
                "Deleting an article from a collapsed file leaves other records intact");
        }
    }
}
