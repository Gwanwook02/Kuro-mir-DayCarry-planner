using System.Runtime.InteropServices;
using System.Windows.Interop;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class ThemeChecks
{
    private static void Menu(Case c)
    {
        Click(c.Main,"OptionsButton"); Click(c.Main,"SettingsButton"); Click(c.Main,"ThemeButton");
    }
    private static System.Windows.Controls.Primitives.Selector Choice(Case c,string axis) => Named<System.Windows.Controls.Primitives.Selector>(c.Main,axis+"Choice");
    private static void Select(Case c,string axis,string id)
    {
        var combo=Choice(c,axis);
        combo.SelectedValue=id;
        Settle(c.Main);
        if (!Equals(combo.SelectedValue,id)) throw new InvalidOperationException("Unknown option "+id);
    }
    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;
    public static void Axes(Case c)
    {
        c.Open();Menu(c);
        c.Check(Choice(c,"Color").Items.Count==3 && Choice(c,"Font").Items.Count==10 && Choice(c,"Ui").Items.Count==10,"Complete 3 × 10 × 10 catalog");
        string[] faces=["","Pretendard","IBM Plex Sans KR","Noto Sans KR","Gowun Dodum","MaruBuri","Gowun Batang","Hahmlet","D2Coding","Pretendard"];
        for(int i=0;i<10;i++)
        {
            Choice(c,"Font").SelectedIndex=i; Choice(c,"Ui").SelectedIndex=9-i;
            if(i>0)
            {
                var resolved=Glyphs(c.Main.FontFamily);
                c.Check(resolved.Contains(faces[i]),"Bundled Korean font "+faces[i],resolved);
            }
            foreach(string mode in new[]{"paper","slate","charcoal"})
            {
                Select(c,"Color",mode);
                c.Check(Choice(c,"Font").SelectedIndex==i && Choice(c,"Ui").SelectedIndex==9-i &&
                    ColorOf(c.Main.Background).ToString()==(mode=="paper"?"#FFF7F8F6":mode=="slate"?"#FF141923":"#FF1C1D1A"),"Independent axes "+mode+" "+i);
            }
        }
    }
    public static void Cancel(Case c)
    {
        c.Open();
        Menu(c);Select(c,"Ui","editorial");
        c.Main.Width=320;Settle(c.Main);
        c.Check(Named<Button>(c.Main,"IdeasTab").ActualWidth==38 && Reachable(Named(c.Main,"OptionsButton"),c.Main),
            "Narrow themed toolbar keeps navigation and options reachable after resizing");
        Click(c.Main,"CancelThemeButton");c.Main.Width=1024;Settle(c.Main);
        var baseline=c.Main.FontFamily.Source;
        foreach(bool escape in new[]{false,true})
        {
            Menu(c);Select(c,"Ui","leftrail"); Select(c,"Font","coding-mono");Select(c,"Color","paper");
            var tabs=Named<StackPanel>(c.Main,"Tabs");
            c.Check(tabs.Orientation==Orientation.Vertical && c.Main.FontFamily.Source.Contains("D2Coding") && ColorOf(c.Main.Background).R==247,"Live rail, font and paper palette");
            if(escape) KeyPress(Named(c.Main,"CancelThemeButton"),Key.Escape);else Click(c.Main,"CancelThemeButton");
            c.Check(tabs.Orientation==Orientation.Horizontal && c.Main.FontFamily.Source==baseline && ColorOf(c.Main.Background).R==28 && !File.Exists(c.StorePath),"Previous appearance restored without saving");
        }
    }
    public static void Restart(Case c)
    {
        c.Seed(new {Version=1,Wishes=new[]{new{Id=Guid.NewGuid(),Title="기존",Body="기록",IsDone=false}}});
        c.Open();Menu(c);
        c.Check(Equals(Choice(c,"Color").SelectedValue,"charcoal") && Equals(Choice(c,"Ui").SelectedValue,"hairline") && Equals(Choice(c,"Font").SelectedValue,"system-clean"),"Missing theme restores three defaults");
        Select(c,"Color","slate");Select(c,"Ui","fluent");Select(c,"Font","gowun-dodum");Click(c.Main,"SaveThemeButton");
        c.Close();c.Open();Menu(c);
        c.Check(Equals(Choice(c,"Color").SelectedValue,"slate") && Equals(Choice(c,"Ui").SelectedValue,"fluent") && Equals(Choice(c,"Font").SelectedValue,"gowun-dodum") && c.Row("Wishes","기존")["Body"]!.ToString()=="기록","Saved axes and legacy content survive restart");
    }
    private static string Glyphs(FontFamily font)
    {
        var text=new FormattedText("한글",Ko,FlowDirection.LeftToRight,new Typeface(font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),14,Brushes.Black,1);
        var drawing=new DrawingGroup();using(var context=drawing.Open())context.DrawText(text,new Point());
        static IEnumerable<string> Faces(Drawing node)
        {
            if(node is GlyphRunDrawing glyph) return glyph.GlyphRun.GlyphTypeface.FamilyNames.Values;
            return node is DrawingGroup group ? group.Children.SelectMany(Faces) : [];
        }
        return string.Join(" ",Faces(drawing));
    }
    public static void Pair(Case c)
    {
        var record=new {Id=Guid.NewGuid(),Title="샘플",Body="한글",Tags=Array.Empty<string>(),Project="",Date=Today};
        c.Seed(new {Version=1,Journal=new[]{record},Ideas=new[]{record}});
        c.Open();Menu(c);Select(c,"Font","hybrid-journal"); Click(c.Main,"SaveThemeButton");
        string ui=Glyphs(Named<Button>(c.Main,"PriorityOpen").FontFamily);
        c.Check(ui.Contains("Pretendard"),"UI uses bundled Pretendard for Korean",ui);
        foreach(bool journal in new[]{true,false})
        {
            RecordChecks.Tab(c,journal);
            var body=Id<TextBlock>(RecordChecks.Workspace(c),"WritingDetailBody");
            string prose=Glyphs(body.FontFamily);
            c.Check(prose.Contains("MaruBuri") && body.LineHeight>24,"Prose uses bundled MaruBuri and spacious lines",prose);
        }
    }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,int attr,out int value,int size);
    public static void Dialogs(Case c)
    {
        c.Open();Menu(c);Select(c,"Color","paper");Click(c.Main,"SaveThemeButton");
        void Inspect(Window w)
        {
            int hr=DwmGetWindowAttribute(new WindowInteropHelper(w).Handle,20,out var dark,4);
            static double Lum(Color col)
            {
                double Channel(byte v)=>v<=10?v/3294.6:Math.Pow((v/255d+.055)/1.055,2.4);
                return Channel(col.R)*.2126+Channel(col.G)*.7152+Channel(col.B)*.0722;
            }
            double bg=Lum(ColorOf(w.Background)), ink=Lum(ColorOf(w.Foreground));
            c.Check(hr==0 && dark==0 && bg>.99 && (bg+.05)/(ink+.05)>=4.5,w.GetType().Name+" light DWM title and AA contrast",$"hr={hr} dark={dark}");
        }
        Dialog(c.Main,"PriorityWindow",()=>Invoke(Named<Button>(c.Main,"PriorityOpen")),Inspect);
        Dialog(c.Main,"WishesWindow",()=>Invoke(Named<Button>(c.Main,"WishesOpen")),Inspect);
        Dialog(c.Main,"DayWindow",()=>KeyPress(CalendarChecks.Cell(c.Main,Today),Key.Enter),Inspect);
    }
}
