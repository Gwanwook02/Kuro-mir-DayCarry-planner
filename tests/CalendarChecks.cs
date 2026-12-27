using System.Security.Cryptography;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media.Imaging;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class CalendarChecks
{
    internal static Border Cell(MainWindow w, DateOnly date) => Named<Grid>(w, "Days").Children.OfType<Border>().Single(e => AName(e) == DayLabel(date));
    private static object Item(string title, DateOnly? day, int order = 0, bool priority = false, DateOnly? due = null, bool done = false) =>
        new { Id = Guid.NewGuid(), Title = title, ScheduledOn = day, DueOn = due, CreatedOn = Today.AddDays(-6),
            CreatedAt = DateTimeOffset.Now.Date.AddDays(-6).AddMinutes(order), IsPriority = priority, CompletedOn = done ? Today : (DateOnly?)null, Subtasks = Array.Empty<object>() };
    private static void Toggle(CheckBox box) { Pattern<IToggleProvider>(box, PatternInterface.Toggle).Toggle(); Drain(); }
    public static void Dialogs(Case c)
    {
        c.Open(1024, 710);
        var w = c.Main;
        var day = Today;
        var cell = Cell(w, day);
        Dialog(w, "DayWindow", () => MouseAt(w, Center(cell, w), 2), list =>
        {
            c.Check(Visible<TextBlock>(list).Any(t => t.Text == DayLabel(day)) && Visible<TextBlock>(list).Any(t => t.Text.Contains("등록된 일정이 없습니다")), "Double-clicking an empty date opens S02 for that day");
            Dialog(list, "ScheduleEditor", () => Invoke(Button(list, "일정 추가")), edit =>
            {
                c.Check(Input(edit, "일정 날짜").Text == Iso(day) && Input(edit, "제목").Text == "", "S03 starts blank with the chosen date");
                Enter(edit, "제목", "버릴 초안");
                Click(Button(edit, "취소"));
            });
            c.Check(!File.Exists(c.StorePath), "Cancelling a new schedule writes no record");
            Dialog(list, "ScheduleEditor", () => Invoke(Button(list, "일정 추가")), edit =>
            {
                c.Check(Input(edit, "제목").Text == "" && Input(edit, "일정 날짜").Text == Iso(day), "Reopening S03 clears the cancelled draft");
                Enter(edit, "제목", "색상표 검토");
                Toggle(Visible<CheckBox>(edit).Single(b => Equals(b.Content, "우선 할 일에 표시")));
                Click(Button(edit, "저장"));
            });
            c.Check(Visible<Button>(list).Any(b => Equals(b.Content, "색상표 검토")), "Saving returns to the refreshed S02 list");
            Dialog(list, "ScheduleEditor", () => Invoke(Button(list, "색상표 검토")), edit =>
            {
                c.Check(Input(edit, "제목").Text == "색상표 검토" && Visible<CheckBox>(edit).Single(b => Equals(b.Content, "우선 할 일에 표시")).IsChecked == true,
                    "Selecting an existing S02 row opens S03 with saved title and priority");
                Enter(edit, "제목", "색상표 최종 검토");
                Click(Button(edit, "저장"));
            });
        });
        var saved = c.Row("Schedule", "색상표 최종 검토");
        c.Check(c.Rows("Schedule").Length == 1 && (string?)saved["ScheduledOn"] == Iso(day) && (bool?)saved["IsPriority"] == true &&
            Visible<TextBlock>(Named(w, "PriorityPane")).Any(t => t.Text == "색상표 최종 검토"), "S02 edits persist one shared calendar and priority item");
        var eventPoint = Center(Button(Cell(w, day), "색상표 최종 검토"), w);
        MouseAt(w, eventPoint);
        c.Check(w.OwnedWindows.Count == 0, "Single click on event leaves agenda open");
        Dialog(w, "DayWindow", () => MouseAt(w, eventPoint, 2), dayList =>
        Dialog(dayList,"ScheduleEditor",()=>Invoke(Button(dayList,"색상표 최종 검토")),edit=>
        {
            c.Check(Input(edit, "제목").Text == "색상표 최종 검토", "Double-click opens day list; its row opens the editor");
            Toggle(Visible<CheckBox>(edit).Single(b => Equals(b.Content, "완료")));
            Click(Button(edit, "저장"));
        }));
        var completed = Button(Cell(w, day), "색상표 최종 검토, 완료");
        c.Check(Visible<TextBlock>(completed).Any(t => t.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true) &&
            (string?)c.Row("Schedule", "색상표 최종 검토")["CompletedOn"] == Iso(Today), "Calendar title shows persisted completion visually and by name");
        Dialog(w, "DayWindow", () => KeyPress(Cell(w, day), Key.Enter), list =>
            c.Check(Visible<Button>(list).Any(b => Equals(b.Content, "✓ 색상표 최종 검토")), "Enter on a populated date opens its current completed item in S02"));
    }

    public static void Overflow(Case c)
    {
        var day = Today;
        var titles = Enumerable.Range(1, 9).Select(n => $"검토 {n}").ToArray();
        c.Seed(new { Version = 1, Schedule = titles.Select((t, i) => Item(t, day, i)).ToArray() });
        c.Open(1024, 710);
        foreach (var width in new[] { 1024, 320 })
        {
            c.Main.Width = width;
            Settle(c.Main);
            var cell = Cell(c.Main, day);
            var buttons = Visible<Button>(cell).ToArray();
            var more = buttons.Single(b => AName(b).EndsWith("개 더 보기"));
            var shown = buttons.Count(b => titles.Contains(AName(b)));
            var hidden = titles.Length - shown;
            if (width == 1024)
            {
                c.Main.Height = 1020;
                Settle(c.Main);
                var tallCell = Cell(c.Main, day);
                c.Check(Visible<Button>(tallCell).Count(b => titles.Contains(AName(b))) == 3 &&
                    Visible<TextBlock>(tallCell).Any(t => t.Text == "+6개"),
                    "A tall calendar shows three of nine titles and the remaining count");
                c.Main.Height = 710;
                Settle(c.Main);
            }
            c.Check(shown <= 3 && AName(more) == $"{DayLabel(day)} 일정 {hidden}개 더 보기" && Visible<TextBlock>(more).Any(t => t.Text == $"+{hidden}개") && Reachable(more, c.Main),
                width + " DIP +N개 count and hit target match exactly the hidden titles", $"visible {shown}, hidden {hidden}");
            var point = Center(more, c.Main);
            MouseAt(c.Main, point);
            Dialog(c.Main, "DayWindow", () => MouseAt(c.Main, point, 2), list =>
                c.Check(Visible<Button>(list).Select(b => b.Content as string).Where(t => titles.Contains(t)).SequenceEqual(titles), width + " DIP overflow opens all nine titles in S02"));
        }
    }

    public static void Screenshot(Case c)
    {
        var month = new DateOnly(Today.Year, Today.Month, 1);
        var samples = new (int Day, string Title)[] { (2, "레벨 구성 검토"), (4, "색상 테스트"), (7, "프로토타입 공유"), (12, "장면 전환 실험"),
            (15, "사운드 시안 확인"), (18, "사용성 점검"), (22, "이펙트 리뷰"), (24, "겨울 빌드 정리"), (28, "월간 회고") };
        var items = samples.Select((s, i) => Item(s.Title, month.AddDays(s.Day - 1), i, done: s.Day < Today.Day)).ToList();
        var busy = new[] { "프리뷰 빌드", "카메라 구도 검토", "조명 프리셋 정리", "입력 반응 테스트", "아트 회의", "일지 작성" };
        items.AddRange(busy.Select((t, i) => Item(t, Today, i + 10, i == 0, i == 0 ? Today.AddDays(1) : null)));
        items.Add(Item("인터페이스 간격 조정", null, priority: true));
        items.Add(Item("플레이테스트 메모 정리", null, priority: true, due: Today.AddDays(3)));
        var wishes = new[] { "밤하늘 색감 연구", "작은 퍼즐 프로토타입 만들기", "사운드 라이브러리 정리" }
            .Select(t => new { Id = Guid.NewGuid(), Title = t, Body = "", IsDone = false }).ToArray();
        c.Seed(new { Version = 1, Schedule = items, Wishes = wishes });
        c.Open(1024, 710);
        var root = (FrameworkElement)c.Main.Content;
        Settle(root);
        c.Check(Math.Abs(root.ActualWidth - 1024) <= 1 && Visible<TextBlock>(Named(c.Main, "WishesPane")).Any(t => t.Text == wishes[0].Title) &&
            Visible<Button>(Cell(c.Main, Today)).Any(b => AName(b).Contains("더 보기")), "1024-DIP real schedule includes synthetic events, overflow and wishes");
        int width = (int)Math.Round(root.ActualWidth), height = (int)Math.Round(root.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(c.Main);
        var pixels = new int[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        var file = Path.Combine(c.Folder, "schedule-1024.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(file)) encoder.Save(stream);
        var distinct = pixels.Distinct().Count();
        c.Check(width == 1024 && height > 480 && distinct > 80, "PNG captures actual WPF content at 1 pixel per DIP", $"{width}×{height}, {distinct} distinct colors");
        c.Note($"PNG {file} | SHA256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}");
    }
}
