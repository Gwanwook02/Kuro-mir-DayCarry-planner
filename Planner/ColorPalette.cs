using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Planner;

internal sealed class ColorPalette : StackPanel
{
    private readonly Button _recent;
    private readonly Func<string?> _last;
    private readonly List<(Button Button,string Color)> _chips=[];
    public string? Selected { get; private set; }
    public bool Changed { get; private set; }
    public static SolidColorBrush? Ink(string? hex) =>
        hex?.Length==7 && hex[0]=='#' && int.TryParse(hex.AsSpan(1),System.Globalization.NumberStyles.HexNumber,null,out var rgb)
            ? new(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb)) : null;

    public ColorPalette(Window owner,string name,string? initial,Func<string?> recent)
    {
        _last=recent; Selected=initial;
        Margin=new Thickness(0,0,0,10);
        Children.Add(Ui.Text(name,"MutedText",12));
        var row=new WrapPanel { Margin=new Thickness(0,4,0,0) };
        Children.Add(row);
        _recent=Chip("최근 사용 색",()=>{ if (_last() is { } color) Choose(color); });
        row.Children.Add(new Border { Width=1,Height=20,Background=Ui.Brush("Muted"),Margin=new Thickness(2,0,6,0) });
        foreach(var (label,color) in new[]{("빨강","#DC5555"),("주황","#ED923E"),("노랑","#E7C644"),("초록","#59AB68"),("파랑","#508FDC"),("남색","#4D59A6"),("보라","#A36ACB")})
        {
            var chip=Chip(label,()=>Choose(color)); chip.Background=Ink(color); _chips.Add((chip,color));
        }
        var custom=Chip("사용자 지정 색",()=>
        {
            var picker=new CustomColorDialog(owner,Ink(Selected)?.Color ?? Colors.White);
            if(picker.ShowDialog()==true) Choose(picker.Hex);
        });
        var rainbow=new LinearGradientBrush { StartPoint=new Point(0,1),EndPoint=new Point(1,0) };
        for(int i=0;i<_chips.Count;i++) rainbow.GradientStops.Add(new GradientStop(Ink(_chips[i].Color)!.Color,i/6.0));
        custom.Background=rainbow;
        Refresh();

        Button Chip(string label,Action click)
        {
            var button=Ui.Button("",click);
            button.MinHeight=button.MinWidth=0;button.Height=button.Width=24;
            button.Padding=new Thickness(0);button.Margin=new Thickness(0,0,4,0);
            button.ToolTip=label;AutomationProperties.SetName(button,label);row.Children.Add(button);
            return button;
        }
    }
    private void Choose(string color) { Selected=color;Changed=true;Refresh(); }
    public void Refresh()
    {
        _recent.Background=Ink(_last()) ?? Brushes.Transparent;
        _recent.IsEnabled=Ink(_last())!=null;
        foreach(var (button,color) in _chips) button.BorderBrush=Ui.Brush(color==Selected?"Ink":"Rule");
    }
}

internal sealed class CustomColorDialog : PlannerDialog
{
    public string Hex { get; private set; }="";
    public CustomColorDialog(Window owner,Color color) : base(owner,"사용자 지정 색",360,310)
    {
        var panel=new StackPanel();
        var preview=new Border {Height=28,Margin=new Thickness(0,0,0,8)};
        panel.Children.Add(preview);
        var channels=new List<Slider>();
        foreach(var (name,value) in new[]{("R",color.R),("G",color.G),("B",color.B)})
        {
            var slider=new Slider {Minimum=0,Maximum=255,Value=value,IsSnapToTickEnabled=true,TickFrequency=1};
            channels.Add(slider);
            var label=Ui.Text($"{name}  {value}","MutedText",12);
            panel.Children.Add(label);panel.Children.Add(slider);AutomationProperties.SetName(slider,name);
            slider.ValueChanged+=(_,_)=>{label.Text=$"{name}  {slider.Value:0}";Paint();};
        }
        void Paint()
        {
            Hex="#"+string.Concat(channels.Select(s=>((byte)s.Value).ToString("X2")));
            preview.Background=ColorPalette.Ink(Hex);
        }
        Paint();
        panel.Children.Add(Ui.Actions(Ui.Button("취소",Close),Ui.Button("선택",()=>DialogResult=true,"AccentButton")));
        SetContent(Ui.Scroll(panel));
    }
}
