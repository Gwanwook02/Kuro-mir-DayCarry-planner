using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class ThreadChecks
{
    private static object Item(string title, bool done=false, DateTimeOffset? stamp=null) => new
    {
        Id=Guid.NewGuid(), Title=title, ScheduledOn=Today, CreatedOn=Today, CreatedAt=DateTimeOffset.Now,
        IsPriority=true, CompletedOn=done?Today:(DateOnly?)null, CompletedAt=stamp,
        Subtasks=new[]{new { Id=Guid.NewGuid(), Title="리허설",IsDone=false }}
    };
    private static void Toggle(FrameworkElement list,string name)
    {
        var check=Visible<CheckBox>(list).Single(b=>AName(b)==name);
        Pattern<IToggleProvider>(check,PatternInterface.Toggle).Toggle();Settle(list);
    }
    public static void Priority(Case c)
    {
        c.Seed(new {Version=1,Schedule=new[]{Item("발표")}});
        c.Open(1024,710);
        var panel=Named(c.Main,"PriorityPreview");
        bool Has(string title) => Visible<TextBlock>(panel).Any(t=>t.Text==title);
        c.Check(!Has("리허설") && Visible<CheckBox>(panel).Count()==1,"Collapsed agenda shows only the parent completion checkbox");
        Click(Button(panel,"발표 세부 작업 펼치기"));
        c.Check(Has("리허설") && (bool?)c.Row("Schedule","발표")["SubtasksExpanded"]==true,"Agenda expands priority steps and saves the state");
        Toggle(panel,"리허설");
        c.Check((bool?)c.Row("Schedule","발표")["Subtasks"]![0]!["IsDone"]==true &&
            c.Row("Schedule","발표")["CompletedAt"] is null && Visible<TextBlock>(panel).Single(t=>t.Text=="리허설").TextDecorations?.Count>0,
            "Agenda checks and strikes through only the selected priority step");
        Click(Button(panel,"발표 세부 작업 접기"));
        c.Check(!Has("리허설") && c.Row("Schedule","발표")["CompletedAt"] is null,"Agenda collapses steps without completing priority");
        Toggle(panel,"발표 완료");
        c.Check(c.Row("Schedule","발표")["CompletedAt"] is not null,"Agenda completion sets the same timestamp as detail");
        Toggle(panel,"발표 완료");
        c.Check(c.Row("Schedule","발표")["CompletedAt"] is null,"Agenda undo clears completion");
        Dialog(c.Main,"PriorityWindow",()=>Invoke(Named<Button>(c.Main,"PriorityOpen")),list=>
        {
            var down=Button(list,"발표 세부 작업 펼치기");
            var path=(System.Windows.Shapes.Polyline)down.Content;
            c.Check(down.Width==down.Height && down.BorderThickness.Left==1 && path.Points[1].Y>path.Points[0].Y,"Square button with downward chevron");
            Click(down);
            path=(System.Windows.Shapes.Polyline)Button(list,"발표 세부 작업 접기").Content;
            c.Check(path.Points[1].Y<path.Points[0].Y && Has("리허설") && Button(panel,"발표 세부 작업 접기").IsVisible,"Detail and agenda share expanded priority state");
            c.Check(Visible<CheckBox>(list).Single(b=>AName(b)=="리허설").IsChecked==true,"Priority detail sees agenda step completion");
            Toggle(list,"리허설");Toggle(list,"발표 완료");
            c.Check(Visible<TextBlock>(panel).Single(t=>t.Text=="발표").TextDecorations?.Count>0,"Newly completed priority remains struck through");
        });
        var stamp=c.Row("Schedule","발표")["CompletedAt"]!.ToString();
        c.Close();c.Open(1024,710); panel=Named(c.Main,"PriorityPreview");
        c.Check(Has("리허설") && Has("발표"),"Reopen restores completed priority and expansion");
        Toggle(panel,"리허설");
        Toggle(panel,"리허설");
        c.Check((bool?)c.Row("Schedule","발표")["Subtasks"]![0]!["IsDone"]==false &&
            c.Row("Schedule","발표")["CompletedAt"]!.ToString()==stamp,"Undoing a step keeps the priority completion timestamp");
        Dialog(c.Main,"PriorityWindow",()=>Invoke(Named<Button>(c.Main,"PriorityOpen")),list=>
        {
            Click(Button(list,"완료"));Click(Button(list,"발표 세부 작업 접기"));
            c.Check(!Has("리허설") && c.Row("Schedule","발표")["CompletedAt"]!.ToString()==stamp,"Collapsing completed record preserves completion clock");
            Toggle(list,"발표 완료");
            c.Check(c.Row("Schedule","발표")["CompletedAt"] is null && Has("발표"),"Undo clears completion clock");
        });
    }
    public static void Expiry(Case c)
    {
        var expiry=DateTimeOffset.Now.AddSeconds(5);
        c.Seed(new {Version=1,Schedule=new[]{Item("경계",true,expiry.AddHours(-12)),Item("만료",true,DateTimeOffset.Now.AddHours(-12)),Item("이전 기록",true)}});
        c.Open(1024,710);
        var panel=Named(c.Main,"PriorityPreview");
        bool Has(string title)=>Visible<TextBlock>(panel).Any(t=>t.Text==title);
        c.Check(Has("경계")&&!Has("만료")&&!Has("이전 기록"),"Only completed records under 12 hours appear");
        while(DateTimeOffset.Now<expiry.AddMilliseconds(300)){Drain();Thread.Sleep(25);}
        Drain();
        c.Check(!Has("경계"),"Sidebar refreshes automatically at expiry");
        Dialog(c.Main,"PriorityWindow",()=>Invoke(Named<Button>(c.Main,"PriorityOpen")),list=>
        {
            Click(Button(list,"완료"));
            c.Check(new[]{"경계","만료","이전 기록"}.All(title=>Visible<TextBlock>(list).Any(t=>t.Text==title)),"Expired and legacy records remain in completed detail");
        });
    }
}
