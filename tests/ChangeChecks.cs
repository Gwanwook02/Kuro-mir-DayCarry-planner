using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class ChangeChecks
{
    public static void Deletion(Case c)
    {
        c.Open(1024, 710);
        foreach (var journal in new[] { true, false })
        {
            RecordChecks.Tab(c, journal);
            foreach (var title in new[] { "남길 글", "삭제할 글" })
                RecordChecks.Edit(c, true, e => { RecordChecks.Field(e, "Title", title); RecordChecks.Commit(e); });
            var list = Id<ListBox>(RecordChecks.Workspace(c), "WritingList");
            Choose(list, "삭제할 글");
            if (!journal) Click(Id<Button>(RecordChecks.Workspace(c), "WritingPromote"));
            void Confirm(string choice) => Dialog(c.Main, "DeleteWritingDialog",
                () => Invoke(Id<Button>(RecordChecks.Workspace(c), "WritingDelete")), d =>
                {
                    c.Check(Visible<TextBlock>(d).Any(t => t.Text.Contains("삭제할 글")), "Confirmation identifies selected record");
                    Click(Button(d, choice));
                });
            Confirm("취소");
            c.Check(Names(list).Length == 2, "Cancelling preserves both records");
            Confirm("삭제");
            c.Check(Names(list).SequenceEqual(new[]{"남길 글"}) && c.Rows(journal ? "Journal" : "Ideas").Length == 1,
                "Delete removes only selected record from list and store");
        }
        c.Check(c.Row("Wishes","삭제할 글") != null, "Promoted wish survives source deletion");
    }

    public static void Wishes(Case c)
    {
        c.Seed(new { Version=1, Wishes=new[]{new {Id=Guid.NewGuid(),Title="기존 항목",Body="",IsDone=false}}});
        c.Open(1024, 710);
        foreach(var (name,type) in new[]{("PriorityOpen","PriorityWindow"),("WishesOpen","WishesWindow")})
        {
            var target=Center(Named(c.Main,name),c.Main);
            MouseAt(c.Main,target);
            Dialog(c.Main,type,()=>MouseAt(c.Main,target,2),w=>c.Check(w.IsVisible,"Double-click opens "+type));
        }
        var row=Visible<TextBlock>(Named(c.Main,"WishesPreview")).Single(t=>t.Text=="기존 항목");
        var point=Center(row,c.Main);
        MouseAt(c.Main,point);
        Dialog(c.Main,"WishesWindow",()=>MouseAt(c.Main,point,2),list=>
        {
            Dialog(list,"WishEditor",()=>Invoke(Button(list,"수정")),edit=>
            {
                Click(Button(edit,"세부 작업 추가"));
                Enter(edit,"세부 작업 내용","단계 하나");
                Click(Button(edit,"저장"));
            });
            c.Check(!Visible<CheckBox>(list).Any(), "Wish steps initially collapsed");
            Click(Button(list,"기존 항목 세부 작업 펼치기"));
            var step=Visible<CheckBox>(list).Single(b=>AName(b)=="단계 하나");
            Pattern<IToggleProvider>(step,PatternInterface.Toggle).Toggle(); Settle(list);
            var wish=c.Row("Wishes","기존 항목");
            c.Check((bool?)wish["Subtasks"]![0]!["IsDone"]==true && (bool?)wish["IsDone"]==false,"Subtask completion persists independently");
            Dialog(list,"WishEditor",()=>Invoke(Button(list,"수정")),edit=>
            {
                Click(Button(edit,"삭제"));
                Click(Button(edit,"취소"));
            });
            c.Check(c.Row("Wishes","기존 항목")["Subtasks"]!.AsArray().Count==1,"Cancel discards subtask removal");
        });
        c.Close(); c.Open(1024,710);
        var preview=Named(c.Main,"WishesPreview");
        c.Check(Visible<TextBlock>(preview).Any(t=>t.Text=="단계 하나") && Button(preview,"기존 항목 세부 작업 접기").IsVisible &&
            Visible<CheckBox>(preview).Count()==2,"Wish sidebar restores both step and parent completion checkboxes");
        CheckBox WishStep() => Visible<CheckBox>(preview).Single(b=>AName(b)=="단계 하나");
        Pattern<IToggleProvider>(WishStep(),PatternInterface.Toggle).Toggle();
        Settle(c.Main);
        c.Check((bool?)c.Row("Wishes","기존 항목")["Subtasks"]![0]!["IsDone"]==false,"Agenda unchecks a completed wish step");
        Pattern<IToggleProvider>(WishStep(),PatternInterface.Toggle).Toggle();
        Settle(c.Main);
        c.Check(WishStep().IsChecked==true && (bool?)c.Row("Wishes","기존 항목")["IsDone"]==false,
            "Completing a wish step in the agenda keeps the wish open");
        Click(Button(preview,"기존 항목 세부 작업 접기"));
        c.Check(!Visible<TextBlock>(preview).Any(t=>t.Text=="단계 하나"),"Agenda collapses wish steps");
        Click(Button(preview,"기존 항목 세부 작업 펼치기"));
        c.Check(Visible<TextBlock>(preview).Any(t=>t.Text=="단계 하나") &&
            (bool?)c.Row("Wishes","기존 항목")["SubtasksExpanded"]==true,"Agenda expands wish steps and saves the state");
        Dialog(c.Main,"WishesWindow",()=>Invoke(Named<Button>(c.Main,"WishesOpen")),list=>
        {
            c.Check(Visible<CheckBox>(list).Single(b=>AName(b)=="단계 하나").IsChecked==true,"Reopened wish retains checked subtask");
            Click(Button(list,"기존 항목 세부 작업 접기"));
            c.Check(!Visible<TextBlock>(preview).Any(t=>t.Text=="단계 하나"),"Collapsing wish hides sidebar steps");
        });
        Pattern<IToggleProvider>(Visible<CheckBox>(preview).Single(),PatternInterface.Toggle).Toggle();Settle(c.Main);
        c.Check((bool?)c.Row("Wishes","기존 항목")["IsDone"]==true && !Visible<CheckBox>(preview).Any(),"Wish sidebar completion removes the finished item");
        Dialog(c.Main,"WishesWindow",()=>Invoke(Named<Button>(c.Main,"WishesOpen")),list=>
        {
            Click(Button(list,"완료"));
            c.Check(Visible<TextBlock>(list).Any(t=>t.Text=="기존 항목"),"Completed wish remains in the detail list");
        });
    }
}
