using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class RecordChecks
{
    public static FrameworkElement Workspace(Case c) => Named(c.Main, "Workspace");
    public static void Tab(Case c, bool journal) => Click(c.Main, journal ? "JournalTab" : "IdeasTab");
    public static void Field(Window editor, string id, string value) => Pattern<IValueProvider>(Id<TextBox>(editor, "Writing" + id), PatternInterface.Value).SetValue(value);
    public static void Commit(Window editor) => Click(Id<Button>(editor, "WritingSave"));
    public static void Edit(Case c, bool create, Action<Window> interact) => Dialog(c.Main, "WritingEditor",
        () => Invoke(Id<Button>(Workspace(c), create ? "WritingNew" : "WritingEdit")), interact);

    public static bool ShowsDate(TextBlock label, DateOnly? expected)
    {
        if (!label.IsVisible || !label.Text.Contains("작성일")) return false;
        if (expected is null) return label.Text == "작성일 미상";
        int[] digits = Regex.Matches(label.Text, @"\d+").Select(n => int.Parse(n.Value, CultureInfo.InvariantCulture)).ToArray();
        return digits.SequenceEqual(new[] { expected.Value.Year, expected.Value.Month, expected.Value.Day });
    }
    public static void Read(Case c, string title, string body, DateOnly? day, string stage)
    {
        var view = Workspace(c);
        var list = Id<ListBox>(view, "WritingList");
        var row = list.SelectedItem as ListBoxItem ?? throw new InvalidOperationException("Expected a selected reading row: " + title);
        list.ScrollIntoView(row);
        Settle(view);
        c.Check(AName(row) == title && Id<TextBlock>(view, "WritingDetailTitle").Text == title &&
            Id<TextBlock>(view, "WritingDetailBody").Text.ReplaceLineEndings() == body.ReplaceLineEndings(), stage + " shows the selected title and body");
        var rowDay = Id<TextBlock>(row, "WritingRowCreatedOn");
        var detailDay = Id<TextBlock>(view, "WritingDetailCreatedOn");
        c.Check(row.IsLoaded && rowDay.ActualHeight > 0 && detailDay.ActualHeight > 0 && Within(Bounds(list, c.Main), Bounds(rowDay, c.Main)) &&
            Within(new Rect(c.Main.RenderSize), Bounds(detailDay, c.Main)) && ShowsDate(rowDay, day) && ShowsDate(detailDay, day),
            stage + " shows the creation day in list and detail", rowDay.Text + " / " + detailDay.Text);
    }
    private static string Text(JsonObject row, string key) => row[key]?.GetValue<string>() ?? "";
    private static DateOnly VerifyFirstSave(Case c, JsonObject record, DateTimeOffset before, DateTimeOffset after)
    {
        var stamp = DateTimeOffset.Parse(Text(record, "CreatedAt"), CultureInfo.InvariantCulture);
        var day = DateOnly.FromDateTime(stamp.LocalDateTime);
        c.Check(stamp >= before && stamp <= after && Text(record, "CreatedOn") == Iso(day),
            "Creation timestamp falls inside the Save action and agrees with the stored local day", $"{before:O} ≤ {stamp:O} ≤ {after:O}");
        return day;
    }

    public static void Journal(Case c)
    {
        c.Open(1024, 710);
        Tab(c, true);
        Edit(c, true, e => { Field(e, "Title", "취소할 메모"); Click(Id<Button>(e, "WritingCancel")); });
        c.Check(!File.Exists(c.StorePath) && Id<ListBox>(Workspace(c), "WritingList").Items.Count == 0, "Cancelling a new journal before its first save leaves no entry");
        var recordDate = Today.AddDays(-12);
        DateTimeOffset before = default, after = default;
        const string title = "입력 지연 조사", body = "저장 전 입력 이벤트를 확인했다.";
        Edit(c, true, e =>
        {
            c.Check(ShowsDate(Id<TextBlock>(e, "WritingEditorCreatedOn"), Today), "New journal shows a read-only creation day");
            Field(e, "Title", title); Field(e, "Body", body); Field(e, "RecordDate", Iso(recordDate));
            Field(e, "Project", "플래너"); Field(e, "Tags", "WPF, 입력");
            before = DateTimeOffset.Now; Commit(e); after = DateTimeOffset.Now;
        });
        var first = c.Row("Journal", title);
        var created = VerifyFirstSave(c, first, before, after);
        Read(c, title, body, created, "First journal save");
        c.Check(Text(first, "Date") == Iso(recordDate) && Visible<TextBlock>(Workspace(c)).Any(t => t.Text.Contains("기록 날짜 " + Iso(recordDate))),
            "Backdated journal record date is distinct from creation day in storage and detail");
        var future = Today.AddDays(25);
        string edited = title + " 후속", editedBody = body + " 다음 빌드에서 수정했다.";
        Edit(c, false, e =>
        {
            c.Check(ShowsDate(Id<TextBlock>(e, "WritingEditorCreatedOn"), created) && Id<TextBox>(e, "WritingRecordDate").Text == Iso(recordDate),
                "Edit dialog preserves the creation label and the separate record-date field");
            Field(e, "RecordDate", Iso(future)); Field(e, "Title", edited); Field(e, "Body", editedBody); Commit(e);
        });
        var updated = c.Row("Journal", edited);
        c.Check(c.Rows("Journal").Length == 1 && Text(first, "Id") == Text(updated, "Id") && Text(first, "CreatedAt") == Text(updated, "CreatedAt") && Text(updated, "Date") == Iso(future),
            "Changing journal date into the future edits the same entry and preserves the exact first timestamp");
        c.Close(); c.Open(1024, 710); Tab(c, true);
        Read(c, edited, editedBody, created, "Freshly reopened journal");
        c.Check(Visible<TextBlock>(Workspace(c)).Any(t => t.Text.Contains("기록 날짜 " + Iso(future))), "Reopened journal displays its edited record date");
    }

    public static void Ideas(Case c)
    {
        c.Open(1024, 710);
        Tab(c, false);
        const string title = "안개 속 등대", body = "조명 변화로 길을 안내한다.";
        DateTimeOffset before = default, after = default;
        Edit(c, true, e =>
        {
            c.Check(ShowsDate(Id<TextBlock>(e, "WritingEditorCreatedOn"), Today) && Visible<TextBox>(e).Count() == 2, "New idea has title, body and a read-only creation day");
            Field(e, "Title", title); Field(e, "Body", body);
            before = DateTimeOffset.Now; Commit(e); after = DateTimeOffset.Now;
        });
        var first = c.Row("Ideas", title);
        var created = VerifyFirstSave(c, first, before, after);
        Read(c, title, body, created, "First idea save");
        string title2 = title + " 연출", body2 = body + " 낮은 안개를 추가한다.";
        Edit(c, false, e => { Field(e, "Title", title2); Field(e, "Body", body2); Commit(e); });
        var updated = c.Row("Ideas", title2);
        c.Check(c.Rows("Ideas").Length == 1 && Text(first, "Id") == Text(updated, "Id") && Text(first, "CreatedAt") == Text(updated, "CreatedAt"),
            "Idea edit retains its ID and exact first timestamp");
        Click(Id<Button>(Workspace(c), "WritingPromote"));
        Click(Id<Button>(Workspace(c), "WritingPromote"));
        var wish = c.Row("Wishes", title2);
        c.Check(c.Rows("Wishes").Length == 1 && Text(wish, "SourceIdeaId") == Text(first, "Id") && Text(wish, "Body") == body2, "Promoting twice creates one wishlist item linked to the original idea");
        c.Close(); c.Open(1024, 710);
        var pane = Named(c.Main, "WishesPane");
        c.Check(Visible<TextBlock>(pane).Any(t => t.Text == title2) && !Visible<TextBlock>(pane).Any(t => t.Text == body2), "Reopened schedule wishlist preview shows the promoted title");
        Dialog(c.Main, "WishesWindow", () => Invoke(Named<Button>(c.Main, "WishesOpen")), list =>
            c.Check(Visible<TextBlock>(list).Any(t => t.Text == title2) && Visible<TextBlock>(list).Any(t => t.Text == body2), "Wishlist heading opens the promoted title and complete body"));
        Tab(c, false); Read(c, title2, body2, created, "Freshly reopened idea");
    }

    public static void LegacyIdea(Case c)
    {
        var id = Guid.NewGuid();
        const string title = "옛 조명 아이디어", body = "불빛이 서서히 바뀐다.";
        c.Seed(new { Version = 1, Ideas = new[] { new { Id = id, Title = title, Body = body } } });
        var bytes = File.ReadAllBytes(c.StorePath);
        c.Open(1024, 710); Tab(c, false);
        Read(c, title, body, null, "Legacy idea with both creation fields missing");
        c.Check(File.ReadAllBytes(c.StorePath).SequenceEqual(bytes), "Reading an undated v1 record does not rewrite it");
        const string changed = body + " 색을 더한다.";
        Edit(c, false, e =>
        {
            c.Check(ShowsDate(Id<TextBlock>(e, "WritingEditorCreatedOn"), null), "Legacy editor identifies the unknown creation day");
            Field(e, "Body", changed); Commit(e);
        });
        var row = c.Row("Ideas", title);
        c.Check(c.Rows("Ideas").Length == 1 && Text(row, "Id") == id.ToString() && row["CreatedAt"] is null && row["CreatedOn"] is null,
            "Editing a v1 idea retains its ID and leaves both creation fields unknown");
        c.Close(); c.Open(320, 710); Tab(c, false);
        Read(c, title, changed, null, "Narrow view after legacy reload");
        var list = Id<ListBox>(Workspace(c), "WritingList");
        var heading = Id<TextBlock>(Workspace(c), "WritingDetailTitle");
        c.Check(Bounds(list, c.Main).Bottom <= Bounds(heading, c.Main).Top + 1 && Within(new Rect(c.Main.RenderSize), Bounds(heading, c.Main)),
            "320-DIP idea list and selected detail stack within the window");
    }

    public static void Filters(Case c)
    {
        object Entry(int day, string title, string text, string project, string tag) => new { Id = Guid.NewGuid(), Date = Today.AddDays(day), Title = title,
            Body = text, Project = project, Tags = new[] { tag }, CreatedAt = DateTimeOffset.Now.AddDays(-4) };
        c.Seed(new { Version = 1, Journal = new[] { Entry(-4, "빌드 오류", "error CS1002 발생", "도구", "C#"), Entry(2, "렌더 실험", "조명을 바꿨다.", "영상", "Blender"),
            Entry(0, "미리보기", "컴파일 설정", "도구", "Blender") } });
        c.Open(1024, 710); Tab(c, true);
        var view = Workspace(c);
        var list = Id<ListBox>(view, "WritingList");
        c.Check(Names(list).SequenceEqual(new[] { "렌더 실험", "미리보기", "빌드 오류" }), "Journal sorts by editable record date even with equal original creation days");
        var filters = Id<Expander>(view, "WritingFilters");
        Pattern<IExpandCollapseProvider>(filters, PatternInterface.ExpandCollapse).Expand();
        Settle(view);
        var project = Id<ComboBox>(view, "WritingProjectFilter");
        var tags = Id<ComboBox>(view, "WritingTagFilter");
        project.SelectedItem = "도구";
        c.Check(Names(list).SequenceEqual(new[] { "미리보기", "빌드 오류" }), "Project filter leaves matching records in date order");
        tags.SelectedItem = "Blender";
        c.Check(Names(list).SequenceEqual(new[] { "미리보기" }), "Project and tag filters intersect");
        project.SelectedIndex = 0;
        c.Check(Names(list).SequenceEqual(new[] { "렌더 실험", "미리보기" }), "Tag filter works independently");
        tags.SelectedIndex = 0;
        var search = Pattern<IValueProvider>(Id<TextBox>(view, "WritingSearch"), PatternInterface.Value);
        search.SetValue("ERROR cs1002");
        c.Check(Names(list).SequenceEqual(new[] { "빌드 오류" }), "Case-insensitive body search finds the error string");
        search.SetValue("렌더");
        c.Check(Names(list).SequenceEqual(new[] { "렌더 실험" }), "Title search finds the corresponding journal");
        search.SetValue("zzzz-no-match");
        c.Check(list.Items.Count == 0 && Visible<TextBlock>(view).Any(t => t.Text.Contains("검색 결과가 없습니다")), "Nonmatching search shows the empty-results message");
        search.SetValue("");
        Choose(list, "빌드 오류");
        Edit(c, false, e =>
        {
            var action = Id<Button>(e, "WritingTemplate");
            Click(action);
            var body = Id<TextBox>(e, "WritingBody");
            var initial = body.Text;
            Click(action);
            c.Check(initial.StartsWith("error CS1002 발생") && body.Text == initial && new[] { "겪은 문제", "해결 방법", "배운 점" }.All(h =>
                initial.ReplaceLineEndings("\n").Split('\n').Count(l => l.Trim() == h) == 1), "Applying the journal template twice preserves existing text and adds each heading once");
            Field(e, "Body", body.Text + "\n후속 수정 확인"); Commit(e);
        });
        c.Close(); c.Open(320, 710); Tab(c, true);
        Choose(Id<ListBox>(Workspace(c), "WritingList"), "빌드 오류");
        var detail = Id<TextBlock>(Workspace(c), "WritingDetailBody");
        c.Check(detail.Text.Contains("후속 수정 확인") && detail.Text.Contains("겪은 문제") && c.Rows("Journal").Length == 3, "Template and follow-up text remain on the same entry in a fresh 320-DIP reading view");
    }
}
