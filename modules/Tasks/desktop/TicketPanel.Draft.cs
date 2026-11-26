using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tasks.Contracts;

namespace Tasks.Desktop;

internal sealed partial class TicketPanel
{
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
        var suggestions=new ScrollViewer { Content=rows,MaxHeight=178,IsVisible=false,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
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
        TicketReference[] found=[]; int serial=0, cursor=0;
        (int Start,int End,string Query)? active=null;
        void Close(){
            ++serial;active=null;found=[];rows.Children.Clear();suggestions.IsVisible=false;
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
            Close();ShowReferences();editor.Focus();
        }
        void Highlight(){
            for(int i=0;i<rows.Children.Count;i++)if(rows.Children[i] is Button b){
                b.Background=i==cursor?wash:panel;b.BorderBrush=i==cursor?accent:line;
                if(i==cursor)b.BringIntoView();
            }
        }
        async Task Search(bool immediate,CancellationToken ct=default){
            var span=MentionAt(editor);
            if(span is null){Close();return;}
            if(!immediate && span==active)return;
            Close();active=span;
            int version=serial;
            try {
                if(!immediate)await Task.Delay(145,ct);
                if(version!=serial||generation!=view)return;
                var result=await client.InvokeAsync<TicketReference[]>("references",new{query=span.Value.Query.Trim()},ct);
                if(version!=serial||generation!=view||ct.IsCancellationRequested)return;
                found=result;cursor=0;suggestions.IsVisible=true;
                if(found.Length==0)rows.Children.Add(Muted("Доступних збігів немає."));
                foreach(var r in found){
                    var b=Action(r.DisplayName,"TasksMention-"+r.ModuleId+"-"+r.EntityId,()=>{SelectReference(r);return Task.CompletedTask;});
                    b.Focusable=false;b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Left;
                    b.Content=Stack(Heading(r.DisplayName,14),Muted(ReferenceLabel(r))); rows.Children.Add(b);
                }
                Highlight();
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            catch(Exception ex){if(version==serial&&view==generation){Close();Report(ex.Message);}}
        }
        void Schedule()=>Dispatcher.UIThread.Post(async()=>{if(view==generation && editor.IsFocused)await Search(false);});
        editor.TextChanged+=(_,_)=>{Sync();Schedule();};
        editor.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.CaretIndexProperty)Schedule();};
        editor.LostFocus+=(_,_)=>Close();
        editor.AddHandler(InputElement.KeyDownEvent,(_,e)=>{
            if(!suggestions.IsVisible)return;
            if(e.Key==Key.Escape){Close();e.Handled=true;return;}
            if(found.Length==0)return;
            if(e.Key is Key.Up or Key.Down){
                cursor=(cursor+(e.Key==Key.Down?1:-1)+found.Length)%found.Length;Highlight();e.Handled=true;
            }else if(e.Key==Key.Enter){SelectReference(found[cursor]);e.Handled=true;}
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        refresh=ct=>editor.IsFocused?Search(true,ct):Task.CompletedTask;

        var levels=new WrapPanel();
        var choices=new List<RadioButton>();
        foreach(var option in Priorities){
            var choice=new RadioButton{Content=Badge(option.Value,false),GroupName="TicketPriority",
                IsChecked=option.Value==draftPriority,Margin=new Thickness(0,0,10,3)};
            Identify(choice,"TasksPriority-"+option.Value);AutomationProperties.SetName(choice,option.Label);
            choice.IsCheckedChanged+=(_,_)=>{if(choice.IsChecked==true){draftPriority=option.Value;Sync();}};
            choice.KeyDown+=(_,e)=>{
                if(e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down))return;
                int next=(choices.IndexOf(choice)+(e.Key is Key.Left or Key.Up?-1:1)+choices.Count)%choices.Count;
                choices[next].IsChecked=true;choices[next].Focus();e.Handled=true;
            };
            choices.Add(choice);levels.Children.Add(choice);
        }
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
        form.Children.Add(suggestions);form.Children.Add(chips);form.Children.Add(Field("Пріоритет",levels));form.Children.Add(Row(submit,hint));
        ShowReferences();Dispatcher.UIThread.Post(()=>editor.Focus());
    }
}
