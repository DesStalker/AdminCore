using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Tasks.Contracts;

namespace Tasks.Desktop;

internal sealed partial class TicketPanel
{
    // TextBlock's default accessibility text omits embedded controls. Read the original ticket
    // description, including every mention, as one contiguous sentence for assistive technology.
    private sealed class TicketDescription : TextBlock
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new DescriptionPeer(this);
        private sealed class DescriptionPeer(TicketDescription owner) : TextBlockAutomationPeer(owner)
        {
            protected override string? GetNameCore() => AutomationProperties.GetName(Owner) ?? base.GetNameCore();
        }
    }

    private void RenderDescription(TextBlock subject, WrapPanel legacyLinks, Ticket ticket)
    {
        var text = ticket.Description;
        AutomationProperties.SetName(subject, text);
        var represented = new HashSet<TicketReference>();
        int cursor = 0;
        foreach (var occurrence in ticket.Mentions)
        {
            var reference = ticket.References.FirstOrDefault(r => (r.ModuleId, r.EntityType, r.EntityId) ==
                (occurrence.ModuleId, occurrence.EntityType, occurrence.EntityId));
            if (reference is null || occurrence.Start < cursor || occurrence.Length < 1 ||
                occurrence.Start > text.Length - occurrence.Length ||
                !text.AsSpan(occurrence.Start, occurrence.Length).SequenceEqual("@" + reference.DisplayName)) continue;
            subject.Inlines!.Add(new Run(text[cursor..occurrence.Start]));
            var chip = new Border { Child = ReferenceContent(reference), Padding = new Thickness(6, 2),
                CornerRadius = new CornerRadius(5), Background = blueFill, BorderBrush = blue, BorderThickness = new Thickness(1) };
            ToolTip.SetTip(chip, ReferenceLabel(reference));
            subject.Inlines.Add(new InlineUIContainer(chip));
            represented.Add(reference);
            cursor = occurrence.Start + occurrence.Length;
        }
        if (cursor == 0) subject.Text = text;
        else subject.Inlines!.Add(new Run(text[cursor..]));
        foreach (var r in ticket.References.Where(r => !represented.Contains(r)))
            legacyLinks.Children.Add(Surface(Stack(ReferenceContent(r),Muted(ReferenceLabel(r))),6));
        legacyLinks.IsVisible = legacyLinks.Children.Count > 0;
    }

    private async Task Open(long id)
    {
        int view=Start($"Заявка #{id}",Back());
        onAccessChanged=()=>Open(id);
        var canManage=client.Can("tasks.manage");
        var badges=Row();var subject=new TicketDescription { TextWrapping=TextWrapping.Wrap };Identify(subject,"TasksTicketDescription");
        var links=Row();
        var people=Stack();var facts=Stack();var history=Stack();history.Spacing=0;
        var main=Stack(Section("Опис заявки",badges,subject,links));
        var side=Stack(Section("Учасники",people),Section("Відомості",facts));
        var columns=Columns(main,side);
        var addedEvents=new HashSet<long>();

        var assignee=Select("TasksAssignee",[new("","Не призначено")],"");
        assignee.HorizontalAlignment=HorizontalAlignment.Stretch;
        assignee.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        // The dropdown popup measures its items independently of the form. Constrain
        // both presentations to the field so a long name/login wraps on either surface.
        var availableNameWidth=new FuncValueConverter<double,double>(width=>Math.Max(80,width-52));
        var staffName=new FuncDataTemplate<Option>((option,_)=>{
            var text=Label(option?.Label??"");
            text.Bind(MaxWidthProperty,new Binding("Bounds.Width") { Source=assignee,Converter=availableNameWidth });
            return text;
        });
        assignee.ItemTemplate=staffName;
        assignee.SelectionBoxItemTemplate=staffName;
        var comment=Editor("TasksComment",4000);comment.MinHeight=56;
        var hint=Muted("");var result=Muted("");result.Foreground=green;
        Identify(result,"TasksResult");AutomationProperties.SetLiveSetting(result,AutomationLiveSetting.Polite);
        Ticket? ticket=null;bool syncing=false,writing=false;int sequence=0;
        if(!edits.TryGetValue(id,out var draft))edits[id]=draft=new EditDraft();
        comment.Text=draft.Comment;
        Segments? status=null, priority=null;
        status=Choices("TasksEditStatus",Statuses,"new",Sync);
        priority=Choices("TasksEditPriority",Priorities,"normal",Sync);
        void Sync(){
            if(syncing||ticket==null||status==null||priority==null)return;
            draft.Status=status.Read()==ticket.Status?null:status.Read();
            draft.Priority=priority.Read()==ticket.Priority?null:priority.Read();
            draft.Assignee=Value(assignee)==(ticket.Assignee??"")?null:Value(assignee);
            draft.Comment=comment.Text??"";
            hint.Text=draft.Status!=null||draft.Priority!=null||draft.Assignee!=null||draft.Comment.Length>0?"Є незбережені зміни":"";
        }
        assignee.SelectionChanged+=(_,_)=>Sync();comment.TextChanged+=(_,_)=>Sync();
        async Task Save(bool sendComment){
            if(writing||ticket==null)return;
            string s=status.Read(),p=priority.Read(),a=Value(assignee),text=comment.Text??"";
            if(sendComment && string.IsNullOrWhiteSpace(text)){comment.Focus();Report("Введіть коментар.");return;}
            writing=true;
            try {
                if(sendComment){
                    await client.InvokeAsync<Created>("comment",new{id,revision=ticket.Revision,text});
                    if(comment.Text==text){draft.Comment="";comment.Text="";}
                }else{
                    await client.InvokeAsync<Created>("update",new{id,revision=ticket.Revision,status=s,priority=p,assignee=a.Length==0?null:a});
                    if(status.Read()==s)draft.Status=null;
                    if(priority.Read()==p)draft.Priority=null;
                    if(Value(assignee)==a)draft.Assignee=null;
                }
                if(view==generation){
                    result.Text=sendComment?"Коментар додано.":"Зміни збережено.";
                    await Load(CancellationToken.None);
                }
            }finally{writing=false;}
        }
        if(canManage){
            var save=Action("Зберегти зміни","TasksUpdate",()=>Save(false),true);
            var send=Action("Додати коментар","TasksAddComment",()=>Save(true));
            main.Children.Add(Section("Обробка заявки",Field("Статус",status.View),Field("Пріоритет",priority.View),
                Field("Відповідальний",assignee),Row(save),
                Field("Коментар",comment),Row(send,hint,result)));
        }
        main.Children.Add(Section("Історія заявки",history));
        void Fact(StackPanel parent,string name,string? value){
            if(string.IsNullOrWhiteSpace(value))return;
            var text=Label(value);AutomationProperties.SetName(text,$"{name} · {value}");
            var pair=Stack(Muted(name),text);pair.Spacing=1;parent.Children.Add(pair);
        }
        async Task Load(CancellationToken ct){
            int current=++sequence;
            var detail=await client.InvokeAsync<Detail>("get",new{id},ct);
            Staff[] staff=canManage?await client.InvokeAsync<Staff[]>("staff",null,ct):[];
            if(current!=sequence||view!=generation||ct.IsCancellationRequested)return;
            var old=ticket;ticket=detail.Ticket;var t=ticket;
            if(old==null){
                RenderDescription(subject,links,t);
            }
            if(old?.Status!=t.Status||old?.Priority!=t.Priority){
                badges.Children.Clear();badges.Children.Add(Badge(t.Status,true));badges.Children.Add(Badge(t.Priority,false));
            }
            if(old==null||old.Assignee!=t.Assignee){
                people.Children.Clear();
                Fact(people,"Автор",string.IsNullOrWhiteSpace(t.AuthorName)?t.Author:$"{t.AuthorName} ({t.Author})");
                Fact(people,"Відповідальний",t.Assignee??"Не призначено");Fact(people,"Місце роботи",t.Profile?.Workplace);
                Fact(people,"Контакт",t.Profile?.Contact);Fact(people,"Примітки профілю",t.Profile?.Notes);
            }
            if(old==null||old.UpdatedAt!=t.UpdatedAt){
                facts.Children.Clear();Fact(facts,"Створено",Date(t.CreatedAt));Fact(facts,"Оновлено",Date(t.UpdatedAt));
            }
            foreach(var change in detail.History)if(addedEvents.Add(change.Id))history.Children.Insert(0,Event(change));
            if(canManage){
                syncing=true;
                try{
                    var options=new List<Option>{new("","Не призначено")};
                    options.AddRange(staff.Select(s=>new Option(s.Username,string.IsNullOrWhiteSpace(s.DisplayName)?s.Username:$"{s.DisplayName} ({s.Username})")));
                    if(t.Assignee is {} a && !options.Any(o=>o.Value==a))options.Add(new(a,a));
                    if(assignee.ItemsSource is not IEnumerable<Option> choices||!options.SequenceEqual(choices))assignee.ItemsSource=options;
                    var target=draft.Assignee??t.Assignee??"";
                    if(Value(assignee)!=target||assignee.SelectedItem==null)assignee.SelectedItem=options.FirstOrDefault(o=>o.Value==target);
                    var state=draft.Status??t.Status;
                    if(status.Read()!=state)status.Set(state);
                    var level=draft.Priority??t.Priority;
                    if(priority.Read()!=level)priority.Set(level);
                }finally{syncing=false;}
                Sync();
            }
            if(old==null)area.Children.Add(columns);
        }
        refresh=Load;
        try{await Load(CancellationToken.None);}catch(Exception ex){if(view==generation)Report(ex.Message);}
    }
}
