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

    private static (int Start,int End,string Query)? MentionAtCaret(MentionEditor editor, int reopened)
    {
        var value=editor.Text??"";
        int end=editor.CaretIndex;
        if(end<=0 || end>value.Length || editor.SelectionStart!=editor.SelectionEnd)return null;
        bool editingKnown=reopened>=0 && reopened<end && value[reopened]=='@';
        int start=editingKnown?reopened:value.LastIndexOf('@',end-1);
        if(start<0 || end-start>201 || editor.Document.Runs.Any(r=>start<r.End && end>r.Start) ||
           (!editingKnown && start>0 && !char.IsWhiteSpace(value[start-1]) && value[start-1]!='(' && !editor.Document.Runs.Any(r=>r.End==start)))return null;
        var query=value[(start+1)..end];
        return query.IndexOfAny(['\r','\n'])>=0?null:(start,end,query);
    }

    private static string SearchQuery(string query)
    {
        query=query.Trim();
        if(query.Length<=100)return query;
        return query[..(char.IsHighSurrogate(query[99])?99:100)];
    }

    private void CreateForm()
    {
        const string help="Введені дані доступні після повернення зі списку заявок. Вихід із модуля або закриття клієнта видалить чернетку.";
        var badgeText=new TextBlock { Text="Чернетка", Foreground=amber, FontSize=12, FontWeight=FontWeight.SemiBold, Focusable=true };
        var badge=new Border { Child=badgeText,
            Background=amberFill, CornerRadius=new CornerRadius(4), Padding=new Thickness(7,3),
            VerticalAlignment=VerticalAlignment.Center };
        Identify(badgeText,"TasksDraftBadge");
        AutomationProperties.SetHelpText(badgeText,help);
        ToolTip.SetTip(badgeText,help);
        badgeText.GotFocus+=(_,_)=>ToolTip.SetIsOpen(badgeText,true);
        badgeText.LostFocus+=(_,_)=>ToolTip.SetIsOpen(badgeText,false);
        int view=Start("Нова заявка",Back(),badge);
        onAccessChanged=()=>{if(!client.Can("tasks.create"))return List();CreateForm();return Task.CompletedTask;};
        var editor=new MentionEditor(draft,ReferenceChip);
        Identify(editor,"TasksDescription");
        editor.CaretIndex=Math.Clamp(draftCaret,0,draft.Text.Length);
        var form=Stack();area.Children.Add(Surface(form));
        var rows=Stack(); rows.Spacing=1;
        var scroll=new ScrollViewer {Content=rows,MaxHeight=202,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var popup=new Popup { PlacementTarget=editor,Placement=PlacementMode.AnchorAndGravity,
            PlacementAnchor=PopupAnchor.BottomLeft,PlacementGravity=PopupGravity.BottomRight,ShouldUseOverlayLayer=true,
            IsLightDismissEnabled=false,Child=Surface(scroll,4) };
        Identify(scroll,"TasksMentionMenu");
        void Sync(){
            draft=editor.Document;
            badge.IsVisible=HasCreateDraft;
        }
        var options=new List<(Button Row,Action Invoke)>(); int serial=0,cursor=0,categoryStart=-1,reopened=-1;
        (int Start,int End,string Query)? MentionAt(MentionEditor box)=>MentionAtCaret(box,reopened);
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
            var refs=editor.Document.References();
            if(editor.Document.Runs.Length>=100 || refs.Length>=12 && !refs.Any(x=>(x.ModuleId,x.EntityType,x.EntityId)==(r.ModuleId,r.EntityType,r.EntityId))){
                Report("Можна додати до 100 згадок і 12 різних об’єктів.");return;
            }
            if(!editor.Replace(span.Value.Start,span.Value.End,"@"+r.DisplayName,r)){
                Report("Опис заявки перевищує 8000 символів.");return;
            }
            category=null;reopened=-1;Close();editor.Focus();
        }
        void Highlight(){
            for(int i=0;i<options.Count;i++){
                var b=options[i].Row;b.Background=i==cursor?wash:panel;b.BorderBrush=i==cursor?accent:panel;
                if(i==cursor)b.BringIntoView();
            }
        }
        void Enter(Category? next){
            if(MentionAt(editor) is not {} span)return;
            category=next;categoryStart=span.Start;
            editor.Replace(span.Start,span.End,"@");editor.Focus();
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
            if(span is null){category=null;reopened=-1;Close();return;}
            if(!immediate && span==active)return;
            if(span.Value.Start!=categoryStart)category=null;
            Close();active=span;
            int version=serial;
            try {
                if(!immediate)await Task.Delay(140,ct);
                if(version!=serial||generation!=view)return;
                Place();rows.Children.Add(Muted("Пошук…"));popup.IsOpen=true;
                var result=await client.InvokeAsync<ReferenceMenu>("reference-menu",new{query=SearchQuery(span.Value.Query),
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
                foreach(var r in result.Items)MenuRow(r.DisplayName,ReferenceLabel(r),r.Icon,
                    "TasksMention-"+r.ModuleId+"-"+r.EntityId,()=>SelectReference(r));
                if(options.Count==0)rows.Children.Add(Muted("Доступних збігів немає."));
                Highlight();
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            catch(Exception ex){if(version==serial&&view==generation){rows.Children.Clear();options.Clear();rows.Children.Add(Muted(ex.Message));popup.IsOpen=true;}}
        }
        void Schedule()=>Dispatcher.UIThread.Post(async()=>{if(view==generation && editor.IsFocused)await Search(false);});
        editor.Changed+=()=>{Sync();Schedule();};
        editor.SearchReopened+=span=>{category=null;reopened=span.Start;_=Search(true);};
        editor.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.CaretIndexProperty){draftCaret=editor.CaretIndex;Schedule();}};
        editor.LostFocus+=(_,_)=>{category=null;reopened=-1;Close();};
        editor.DetachedFromVisualTree+=(_,_)=>Close();
        editor.AddHandler(InputElement.KeyDownEvent,(_,e)=>{
            if(!popup.IsOpen)return;
            if(e.Key==Key.Escape){category=null;reopened=-1;Close();e.Handled=true;return;}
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
            if(string.IsNullOrWhiteSpace(draft.Text)){editor.Focus();Report("Введіть опис заявки.");return;}
            var refs=draft.References().Select(r=>new{r.ModuleId,r.EntityType,r.EntityId}).ToArray();
            var mentions=draft.Runs.Select(r=>new TicketMention(r.Start,r.End-r.Start,r.Reference.ModuleId,r.Reference.EntityType,r.Reference.EntityId)).ToArray();
            form.IsEnabled=false;
            try{
                var made=await client.InvokeAsync<Created>("create",new{description=draft.Text,priority=draftPriority,references=refs,mentions});
                draft=MentionDocument.Empty;draftCaret=0;draftPriority="normal";
                if(view==generation)await Open(made.Id);
            }finally{form.IsEnabled=true;}
        },true);
        form.Children.Add(Field("Опис заявки",editor));
        form.Children.Add(Muted("Введіть @ в описі, щоб додати посилання на об’єкт."));
        form.Children.Add(popup);form.Children.Add(Field("Пріоритет",levels.View));form.Children.Add(Row(submit));
        Sync();Dispatcher.UIThread.Post(()=>editor.Focus());
    }

    private Button ReferenceChip(InlineReference run)
    {
        var reference=run.Reference;
        var chip=new Button {Content=ReferenceContent(reference),Focusable=false,MinHeight=23,MaxWidth=330,Padding=new Thickness(6,1),
            Margin=new Thickness(1,0),CornerRadius=new CornerRadius(5),Background=blueFill,BorderBrush=blue,BorderThickness=new Thickness(1),
            VerticalContentAlignment=VerticalAlignment.Center};
        Identify(chip,"TasksSelectedReference-"+reference.ModuleId+"-"+reference.EntityId);
        AutomationProperties.SetName(chip,reference.DisplayName);
        AutomationProperties.SetHelpText(chip,ReferenceLabel(reference));
        ToolTip.SetTip(chip,(reference.TypeName??reference.EntityType)+" · "+reference.DisplayName);
        return chip;
    }

    private Grid ReferenceContent(TicketReference reference)
    {
        var title=new TextBlock {Text=reference.DisplayName,FontWeight=FontWeight.SemiBold,FontSize=13,
            TextTrimming=TextTrimming.CharacterEllipsis,Foreground=blue,VerticalAlignment=VerticalAlignment.Center};
        var glyph=new TextBlock {Text=IconGlyph(reference.Icon),FontFamily=new FontFamily("Segoe MDL2 Assets"),
            FontSize=14,Foreground=blue,VerticalAlignment=VerticalAlignment.Center};
        var content=new Grid {ColumnDefinitions=new("Auto,*"),ColumnSpacing=5};
        content.Children.Add(glyph);Grid.SetColumn(title,1);content.Children.Add(title);
        return content;
    }
}
