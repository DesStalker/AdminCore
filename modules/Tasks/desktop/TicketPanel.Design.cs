using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Tasks.Contracts;

namespace Tasks.Desktop;

internal sealed partial class TicketPanel
{
    private readonly SolidColorBrush ink = new(), muted = new(), panel = new(), line = new(), wash = new(), accent = new();
    private readonly SolidColorBrush blue = new(), blueFill = new(), green = new(), greenFill = new();
    private readonly SolidColorBrush amber = new(), amberFill = new(), red = new(), redFill = new();

    private void ApplyPalette()
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        void Set(SolidColorBrush brush, string light, string night) => brush.Color = Color.Parse(dark ? night : light);
        Set(ink,"#25232A","#F4EFF2"); Set(muted,"#665E65","#C6B9C1"); Set(panel,"#FFFFFF","#272328");
        Set(line,"#DEDAD8","#4B4149"); Set(wash,"#F6F5F2","#211D22"); Set(accent,"#852441","#F2A5BF");
        Set(blue,"#315B83","#AFD1FC"); Set(blueFill,"#EDF3FA","#2C3848"); Set(amber,"#795000","#F4CB79");
        Set(amberFill,"#FCF1D8","#463B26"); Set(green,"#2C6652","#9ED9BC"); Set(greenFill,"#E8F4EC","#293E35");
        Set(red,"#962E49","#FFADC1"); Set(redFill,"#FAEAED","#49313B"); Foreground=ink;
    }

    private TextBlock Muted(string value) => new() { Text=value, Foreground=muted, FontSize=12, TextWrapping=TextWrapping.Wrap };
    private static StackPanel Stack(params Control[] children)
    {
        var box = new StackPanel { Spacing=8 };
        foreach (var child in children) box.Children.Add(child);
        return box;
    }

    private Control Header(string title, Control[] actions)
    {
        if(actions.Length>0 && AutomationProperties.GetAutomationId(actions[0])=="TasksBack")
        {
            var back=actions[0];back.VerticalAlignment=VerticalAlignment.Center;
            var titleRow=Heading(title,26); titleRow.VerticalAlignment=VerticalAlignment.Center;
            var row=new StackPanel { Orientation=Orientation.Horizontal, Spacing=8, Children={back,titleRow} };
            foreach(var accessory in actions.Skip(1)) row.Children.Add(accessory);
            return row;
        }
        var grid = new Grid { ColumnDefinitions=new("*,Auto"), ColumnSpacing=8 };
        var heading=Heading(title,26); heading.VerticalAlignment=VerticalAlignment.Center;
        grid.Children.Add(heading);
        var tools = Row(actions); Grid.SetColumn(tools,1); grid.Children.Add(tools);
        return grid;
    }

    private Border Surface(Control child, int padding=14) => new()
    {
        Child=child, Padding=new Thickness(padding), CornerRadius=new CornerRadius(7),
        Background=panel, BorderBrush=line, BorderThickness=new Thickness(1)
    };

    private Border Section(string title, params Control[] children) => Surface(Stack([Heading(title,16),..children]));

    private Border Badge(string key,bool status)
    {
        var (sign, color, background) = Semantic(key);
        var title=Choice(status?Statuses:Priorities,key);
        var text=new TextBlock {Text=sign+"  "+title, FontSize=12, FontWeight=FontWeight.SemiBold, Foreground=color};
        AutomationProperties.SetName(text,(status?"Статус · ":"Пріоритет · ")+title);
        return new Border {Background=background, Child=text, HorizontalAlignment=HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Center, Padding=new Thickness(6,3), CornerRadius=new CornerRadius(4)};
    }

    private (string Symbol, SolidColorBrush Color, SolidColorBrush Fill) Semantic(string key) => key switch
    {
        "new" => ("●",blue,blueFill), "in_progress" => ("◐",amber,amberFill), "completed" => ("✓",green,greenFill),
        "high" => ("↑",red,redFill), "low" => ("↓",green,greenFill), _ => ("=",amber,amberFill)
    };

    private sealed record Segments(Control View, Func<string> Read, Action<string> Set);
    private Segments Choices(string prefix, Option[] options, string initial, Action changed)
    {
        string selected=initial;
        var row=new WrapPanel();
        var buttons=new List<Button>();
        void Set(string value)
        {
            selected=value;
            for(int i=0;i<buttons.Count;i++)
            {
                var option=options[i];var b=buttons[i];var (glyph,color,fill)=Semantic(option.Value);
                bool chosen=option.Value==value;
                b.Content=new TextBlock{Text=glyph+"  "+option.Label+(chosen?"  ✓":""),Foreground=color,
                    FontWeight=chosen?FontWeight.Bold:FontWeight.SemiBold};
                b.Background=chosen?fill:panel;b.BorderBrush=chosen?color:line;
                b.BorderThickness=new Thickness(chosen?2:1);
                b.Padding=chosen?new Thickness(8,3):new Thickness(9,4);
                AutomationProperties.SetHelpText(b,chosen?"Вибрано":"Обрати");
            }
        }
        foreach(var option in options)
        {
            var b=new Button{MinHeight=32,CornerRadius=new CornerRadius(5),Margin=new Thickness(0,0,6,3)};
            Identify(b,prefix+"-"+option.Value);AutomationProperties.SetName(b,option.Label);
            void Pick(){Set(option.Value);changed();}
            b.Click+=(_,_)=>Pick();
            b.KeyDown+=(_,e)=>{
                if(e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down))return;
                int i=(buttons.IndexOf(b)+(e.Key is Key.Left or Key.Up?-1:1)+buttons.Count)%buttons.Count;
                Set(options[i].Value);changed();buttons[i].Focus();e.Handled=true;
            };
            buttons.Add(b);row.Children.Add(b);
        }
        Set(initial);
        return new(row,()=>selected,Set);
    }

    private Control QueueCells(Control identity, Control state, Control priority,Control owner, bool headings=false)
    {
        var grid = new Grid { ColumnSpacing=8, RowSpacing=4 };
        grid.Children.Add(identity);grid.Children.Add(state);grid.Children.Add(priority);grid.Children.Add(owner);
        int last=-1;
        void Size(double width)
        {
            int layout=width<460?0:width<730?1:2; if(layout==last)return; last=layout;
            owner.IsVisible=layout==2;
            if(layout==0)
            {
                grid.ColumnDefinitions=new("Auto,*");grid.RowDefinitions=new("Auto,Auto");
                Grid.SetColumnSpan(identity,2);Grid.SetRow(state,1);Grid.SetRow(priority,1);
                Grid.SetColumn(state,0);Grid.SetColumn(priority,1);
                if(headings){state.IsVisible=false;priority.IsVisible=false;}
            }
            else
            {
                state.IsVisible=true;priority.IsVisible=true;grid.ColumnDefinitions=layout==2?new("*,105,98,122"):new("*,105,95");
                grid.RowDefinitions=new("Auto");Grid.SetColumnSpan(identity,1);
                Grid.SetColumn(state,1);Grid.SetRow(state,0);Grid.SetColumn(priority,2);Grid.SetRow(priority,0);
                Grid.SetColumn(owner,layout==2?3:2);
            }
        }
        Size(Bounds.Width>0?Bounds.Width-32:800);
        grid.SizeChanged+=(_,e)=>Size(e.NewSize.Width);
        return grid;
    }

    private Control TicketRow(Ticket t)
    {
        var open=Action("",$"TasksOpen-{t.Id}",()=>Open(t.Id));
        var preview=string.Join(" ",t.Description.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        AutomationProperties.SetName(open,$"#{t.Id} · {preview}");
        var subject=new Grid {ColumnDefinitions=new("Auto,*"),ColumnSpacing=7};
        var id=new TextBlock {Text="#"+t.Id, Foreground=accent, FontSize=12, FontWeight=FontWeight.SemiBold,
            VerticalAlignment=VerticalAlignment.Center};
        subject.Children.Add(id);
        var title=new TextBlock {Text=preview,FontWeight=FontWeight.SemiBold,FontSize=14,TextTrimming=TextTrimming.CharacterEllipsis};
        Grid.SetColumn(title,1);subject.Children.Add(title);
        var by=Muted(Display(t.AuthorName,t.Author)+" · "+Date(t.UpdatedAt));
        by.TextWrapping=TextWrapping.NoWrap;by.TextTrimming=TextTrimming.CharacterEllipsis;
        var identity=Stack(subject,by);identity.Spacing=2;
        open.Content=QueueCells(identity,Badge(t.Status,true),Badge(t.Priority,false),Muted(t.Assignee??"Не призначено"));
        open.HorizontalAlignment=HorizontalAlignment.Stretch;open.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        open.Padding=new Thickness(11,8);open.Background=panel;open.BorderBrush=line;open.BorderThickness=new Thickness(0,1,0,0);
        open.CornerRadius=new CornerRadius(0);
        return open;
    }

    private Control Columns(Control main,Control side)
    {
        var grid=new Grid { ColumnSpacing=12, RowSpacing=10 };
        grid.Children.Add(main);grid.Children.Add(side);
        bool? previous=null;
        void Size(double w)
        {
            var wide=w>=655; if(previous==wide)return; previous=wide;
            grid.ColumnDefinitions=wide?new("2*,*"):new("*");grid.RowDefinitions=wide?new("Auto"):new("Auto,Auto");
            Grid.SetColumn(side,wide?1:0);Grid.SetRow(side,wide?0:1);
        }
        Size(Bounds.Width);grid.SizeChanged+=(_,e)=>Size(e.NewSize.Width);
        return grid;
    }

    private Control Event(Change item)
    {
        string summary=item.Kind switch
        {
            "created"=>"Створено заявку", "comment"=>"Коментар",
            "auto_assignee"=>$"Автоматично призначено · {item.After}",
            "priority"=>$"Пріоритет · {Choice(Priorities,item.Before)} → {Choice(Priorities,item.After)}",
            "status"=>$"Статус · {Choice(Statuses,item.Before)} → {Choice(Statuses,item.After)}",
            _=>$"Відповідальний · {item.Before??"Не призначено"} → {item.After??"Не призначено"}"
        };
        var marker=new Border {Width=7,Height=7,CornerRadius=new CornerRadius(4),Background=item.Kind=="comment"?accent:muted,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,6,0,0)};
        var rail=new Grid {Width=12,Children={new Border {Width=1,Background=line},marker}};
        var eventBody=Stack(Heading(summary,13),Muted(Display(item.ActorName,item.Actor)+" · "+Date(item.At)));
        eventBody.Spacing=3;eventBody.Margin=new Thickness(0,0,0,10);
        if(item.Kind=="comment")eventBody.Children.Add(new Border {Background=wash,Padding=new Thickness(8,6),Child=Label(item.After??"")});
        var grid=new Grid {ColumnDefinitions=new("Auto,*"),ColumnSpacing=7};
        grid.Children.Add(rail);Grid.SetColumn(eventBody,1);grid.Children.Add(eventBody);return grid;
    }
}
