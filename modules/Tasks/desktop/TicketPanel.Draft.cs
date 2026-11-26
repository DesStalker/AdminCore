using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tasks.Contracts;

namespace Tasks.Desktop;

internal sealed partial class TicketPanel
{
    private sealed record Category(string ModuleId,string EntityType,string DisplayName,string? CategoryName,string? Icon);
    private sealed record ReferenceMenu(Category[] Categories,TicketReference[] Items);
    // Standard symbol names are shared by all providers; unknown icons have a neutral fallback.
    private static string IconGlyph(string? name)=>name switch
    {
        "printer"=>"\uE749","building"=>"\uE80F","computer"=>"\uE7F8","software"=>"\uE737",_=>"\uE8B7"
    };

    private static (int Start,int End,string Query)? MentionAt(TextBox editor)
    {
        var value=editor.Text??"";
        int end=editor.CaretIndex;
        if(end<=0 || end>value.Length || editor.SelectionStart!=editor.SelectionEnd)return null;
        int start=value.LastIndexOf('@',end-1);
        if(start<0 || end-start>101 || (start>0 && !char.IsWhiteSpace(value[start-1]) && value[start-1]!='('))return null;
        var query=value[(start+1)..end];
        return query.IndexOfAny(['\r','\n'])>=0?null:(start,end,query);
    }

    private void CreateForm()
    {
        int view=Start("Нова заявка",Back());
        onAccessChanged=()=>{if(!client.Can("tasks.create"))return List();CreateForm();return Task.CompletedTask;};
        var editor=Editor("TasksDescription",8000);
        editor.Text=draftText;
        var form=Stack();area.Children.Add(Surface(form));
        var chips=new WrapPanel();
        var rows=Stack(); rows.Spacing=1;
        var scroll=new ScrollViewer {Content=rows,MaxHeight=202,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var popup=new Popup { PlacementTarget=editor,Placement=PlacementMode.AnchorAndGravity,
            PlacementAnchor=PopupAnchor.BottomLeft,PlacementGravity=PopupGravity.BottomRight,ShouldUseOverlayLayer=true,
            IsLightDismissEnabled=false,Child=Surface(scroll,4) };
        Identify(scroll,"TasksMentionMenu");
        var hint=Muted("");
        AutomationProperties.SetLiveSetting(hint,AutomationLiveSetting.Polite);
        void Sync(){
            draftText=editor.Text??"";
            hint.Text=draftText.Length>0||draftPriority!="normal"||draftRefs.Count>0?"Чернетка у відкритому модулі":"";
        }
        void ShowReferences(){
            chips.Children.Clear();
            foreach(var r in draftRefs){
                var label=Label(r.DisplayName); Identify(label,"TasksSelectedReference-"+r.ModuleId+"-"+r.EntityId);
                ToolTip.SetTip(label,ReferenceLabel(r));
                var remove=Action("×","TasksRemoveReference-"+r.ModuleId+"-"+r.EntityId,()=>{
                    draftRefs.Remove(r);ShowReferences();editor.Focus();return Task.CompletedTask;
                });
                AutomationProperties.SetName(remove,"Вилучити посилання "+r.DisplayName);
                var chip=Surface(Row(label,remove),4);chip.Margin=new Thickness(0,0,5,3);chips.Children.Add(chip);
            }
            Sync();
        }
        var options=new List<(Button Row,Action Invoke)>(); int serial=0,cursor=0,categoryStart=-1;
        Category? category=null;
        (int Start,int End,string Query)? active=null;
        void Close(){
            ++serial;active=null;options.Clear();rows.Children.Clear();popup.IsOpen=false;
        }
        void Place(){
            var presenter=editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
            Rect rect=new(0,editor.Bounds.Height-4,1,1);
            if(presenter!=null){
                var hit=presenter.TextLayout.HitTestTextPosition(editor.CaretIndex);
                var point=presenter.TranslatePoint(hit.TopLeft,editor);
                if(point is {} pt)rect=new Rect(Math.Clamp(pt.X,0,Math.Max(0,editor.Bounds.Width-100)),
                    Math.Clamp(pt.Y,0,Math.Max(0,editor.Bounds.Height-18)),1,Math.Max(16,hit.Height));
            }
            scroll.Width=Math.Max(120,Math.Min(324,editor.Bounds.Width-8));popup.PlacementRect=rect;
        }
        void SelectReference(TicketReference r){
            var span=MentionAt(editor);
            if(span is null||span!=active)return;
            if(!draftRefs.Any(previous=>previous.ModuleId==r.ModuleId && previous.EntityType==r.EntityType && previous.EntityId==r.EntityId)){
                if(draftRefs.Count>=12){Report("Можна додати до 12 посилань.");return;}
                draftRefs.Add(r);
            }
            editor.SelectionStart=span.Value.Start;editor.SelectionEnd=span.Value.End;
            editor.SelectedText=r.DisplayName+" ";editor.CaretIndex=span.Value.Start+r.DisplayName.Length+1;
            category=null;Close();ShowReferences();editor.Focus();
        }
        void Highlight(){
            for(int i=0;i<options.Count;i++){
                var b=options[i].Row;b.Background=i==cursor?wash:panel;b.BorderBrush=i==cursor?accent:panel;
                if(i==cursor)b.BringIntoView();
            }
        }
        void Enter(Category? next){
            if(MentionAt(editor) is not {} span)return;
            category=next;categoryStart=span.Start;editor.SelectionStart=span.Start;editor.SelectionEnd=span.End;
            editor.SelectedText="@";editor.CaretIndex=span.Start+1;editor.Focus();
            _=Search(true);
        }
        void MenuRow(string title,string? subtitle,string? icon,string id,Action run){
            var b=new Button { Focusable=false,HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(6,3),CornerRadius=new CornerRadius(4) };
            Identify(b,id);AutomationProperties.SetName(b,title);b.Click+=(_,_)=>run();
            var glyph=new TextBlock{Text=IconGlyph(icon),FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=17,
                Foreground=accent,VerticalAlignment=VerticalAlignment.Center};
            var text=Stack(Heading(title,13));text.Spacing=0;if(!string.IsNullOrWhiteSpace(subtitle))text.Children.Add(Muted(subtitle));
            var grid=new Grid{ColumnDefinitions=new("22,*"),ColumnSpacing=6};
            grid.Children.Add(glyph);Grid.SetColumn(text,1);grid.Children.Add(text);b.Content=grid;
            options.Add((b,run));rows.Children.Add(b);
        }
        async Task Search(bool immediate,CancellationToken ct=default){
            var span=MentionAt(editor);
            if(span is null){category=null;Close();return;}
            if(!immediate && span==active)return;
            if(span.Value.Start!=categoryStart)category=null;
            Close();active=span;
            int version=serial;
            try {
                if(!immediate)await Task.Delay(140,ct);
                if(version!=serial||generation!=view)return;
                Place();rows.Children.Add(Muted("Пошук…"));popup.IsOpen=true;
                var result=await client.InvokeAsync<ReferenceMenu>("reference-menu",new{query=span.Value.Query.Trim(),
                    moduleId=category?.ModuleId,entityType=category?.EntityType},ct);
                if(version!=serial||generation!=view||ct.IsCancellationRequested)return;
                rows.Children.Clear();cursor=0;
                if(category!=null){
                    var back=new Button {Content="‹  "+(category.CategoryName??category.DisplayName),Focusable=false,
                        HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left};
                    Identify(back,"TasksCategoriesBack");AutomationProperties.SetName(back,"До категорій");back.Click+=(_,_)=>Enter(null);rows.Children.Add(back);
                }
                if(result.Categories.Length>0)rows.Children.Add(Muted("Категорії"));
                foreach(var c in result.Categories)MenuRow(c.CategoryName??c.DisplayName,"Відкрити категорію ›",c.Icon,
                    "TasksCategory-"+c.ModuleId+"-"+c.EntityType,()=>Enter(c));
                if(result.Items.Length>0&&category==null)rows.Children.Add(Muted("Об’єкти"));
                foreach(var r in result.Items)MenuRow(r.DisplayName,ReferenceLabel(r),category?.Icon,
                    "TasksMention-"+r.ModuleId+"-"+r.EntityId,()=>SelectReference(r));
                if(options.Count==0)rows.Children.Add(Muted("Доступних збігів немає."));
                Highlight();
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            catch(Exception ex){if(version==serial&&view==generation){rows.Children.Clear();options.Clear();rows.Children.Add(Muted(ex.Message));popup.IsOpen=true;}}
        }
        void Schedule()=>Dispatcher.UIThread.Post(async()=>{if(view==generation && editor.IsFocused)await Search(false);});
        editor.TextChanged+=(_,_)=>{Sync();Schedule();};
        editor.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.CaretIndexProperty)Schedule();};
        editor.LostFocus+=(_,_)=>{category=null;Close();};
        editor.DetachedFromVisualTree+=(_,_)=>Close();
        editor.AddHandler(InputElement.KeyDownEvent,(_,e)=>{
            if(!popup.IsOpen)return;
            if(e.Key==Key.Escape){category=null;Close();e.Handled=true;return;}
            if(e.Key==Key.Left&&category!=null&&MentionAt(editor)?.Query.Length==0){Enter(null);e.Handled=true;return;}
            if(options.Count==0)return;
            if(e.Key is Key.Up or Key.Down){
                cursor=(cursor+(e.Key==Key.Down?1:-1)+options.Count)%options.Count;Highlight();e.Handled=true;
            }else if(e.Key==Key.Enter){options[cursor].Invoke();e.Handled=true;}
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        refresh=ct=>editor.IsFocused?Search(true,ct):Task.CompletedTask;

        Segments? levels=null;
        levels=Choices("TasksPriority",Priorities,draftPriority,()=>{draftPriority=levels!.Read();Sync();});
        var submit=Action("Створити заявку","TasksSubmit",async()=>{
            if(string.IsNullOrWhiteSpace(editor.Text)){editor.Focus();Report("Введіть опис заявки.");return;}
            var refs=draftRefs.Select(r=>new{r.ModuleId,r.EntityType,r.EntityId}).ToArray();
            form.IsEnabled=false;
            try{
                var made=await client.InvokeAsync<Created>("create",new{description=editor.Text,priority=draftPriority,references=refs});
                draftText="";draftPriority="normal";draftRefs.Clear();
                if(view==generation)await Open(made.Id);
            }finally{form.IsEnabled=true;}
        },true);
        form.Children.Add(Field("Опис заявки",editor));
        form.Children.Add(Muted("Введіть @ в описі, щоб додати посилання на об’єкт."));
        form.Children.Add(popup);form.Children.Add(chips);form.Children.Add(Field("Пріоритет",levels.View));form.Children.Add(Row(submit,hint));
        ShowReferences();Dispatcher.UIThread.Post(()=>editor.Focus());
    }
}
