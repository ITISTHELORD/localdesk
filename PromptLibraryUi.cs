using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LocalDesk;

public sealed partial class MainWindow{
    async Task ShowPromptLibrary(){
        if(busy||sendingRequest)return;
        var chatId=current.Id;
        List<PromptTemplate> items;
        try{items=PromptTemplateLibrary.Read(store.Root);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){
            status.Text="Could not read the private prompt library. Existing data was not changed.";return;
        }
        var dlg=UtilityWindow("Private prompt library",710,630);
        var list=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch};
        var name=new TextBox{PlaceholderText="Template name",MaxLength=100};
        var body=new TextBox{PlaceholderText="Example: Summarise {{topic}} for {{audience}}.",AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=115,MaxLength=8000};
        var scope=new CheckBox{Content="Only available in this chat",IsChecked=true};
        var notes=EvidenceText("");
        var pane=new StackPanel{Spacing=8,Margin=new Thickness(20)};
        var fill=Button("Fill variables and preview",async(_,_)=>{
            if(list.SelectedItem is not PromptTemplate item)return;
            string? rendered=await FillPromptTemplate(dlg,item,chatId);
            if(rendered==null)return;
            if(current.Id!=chatId||busy||sendingRequest){notes.Text="Chat or run state changed; nothing was inserted.";return;}
            var before=input.Text??"";
            string combined=before.Length==0?rendered:before+"\n\n"+rendered;
            if(combined.Length>48000){notes.Text="Existing draft plus this template exceeds 48,000 characters.";return;}
            input.Text=combined;CaptureDraft();dlg.Close();
        });
        var remove=Button("Delete saved template",null); var edit=Button("Save template",null); remove.Click+=async(_,_)=>{
            if(list.SelectedItem is not PromptTemplate item)return;
            var confirm=UtilityWindow("Delete this template?",450,170);
            var prompt=new StackPanel{Spacing=12,Margin=new Thickness(20)};
            prompt.Children.Add(EvidenceText("This removes the saved template, not any chats."));
            prompt.Children.Add(Button("Delete template",(_,_)=>confirm.Close(true)));
            prompt.Children.Add(Button("Cancel",(_,_)=>confirm.Close(false)));
            confirm.Content=prompt;
            if(!await confirm.ShowDialog<bool>(dlg))return;
            Commit(items.Where(x=>x.Id!=item.Id).ToList(),null,"Template deleted.");
        };
        edit.Click+=(_,_)=>{
            try{
                if(current.Id!=chatId)throw new IOException("Chat changed; reopen the library.");
                var existing=list.SelectedItem as PromptTemplate;
                var item=PromptTemplateLibrary.Make(existing?.Id,name.Text,body.Text,scope.IsChecked==true?chatId:null);
                var updated=items.Where(x=>x.Id!=item.Id).Append(item).ToList();
                Commit(updated,item.Id,"Template saved locally. No tools were authorised.");
            }catch(IOException e){notes.Text=e.Message;}
        };
        void Commit(List<PromptTemplate> next,string? selected,string success){
            try{PromptTemplateLibrary.Save(store.Root,next);items=next;Refresh(selected);notes.Text=success;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){notes.Text="Could not save the private prompt library. Previous data was preserved.";}
        }
        void Refresh(string? id){
            var visible=items.Where(x=>PromptTemplateLibrary.Visible(x,chatId)).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            list.ItemsSource=visible;list.SelectedItem=visible.FirstOrDefault(x=>x.Id==id);ApplySelection();
        }
        void ApplySelection(){
            var item=list.SelectedItem as PromptTemplate;
            name.Text=item?.Name??"";body.Text=item?.Body??"";scope.IsChecked=item?.ChatId!=null||item==null;
            edit.Content=item==null?"Save new template":"Save changes";
            fill.IsEnabled=remove.IsEnabled=item!=null;
        }
        list.SelectionChanged+=(_,_)=>ApplySelection();
        pane.Children.Add(EvidenceText("Saved on this PC in the LocalDesk profile. Templates never run automatically. Inserting a template adds draft text only; it grants no access to files, commands, web or tools. Review the draft before sending."));
        pane.Children.Add(EvidenceText("Template scope: current chat only, or manually available in any chat."));
        pane.Children.Add(list);
        pane.Children.Add(Button("New template",(_,_)=>{list.SelectedItem=null;ApplySelection();notes.Text="";name.Focus();}));
        pane.Children.Add(name);pane.Children.Add(body);pane.Children.Add(scope);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        actions.Children.Add(edit);actions.Children.Add(fill);actions.Children.Add(remove);
        pane.Children.Add(actions);pane.Children.Add(notes);
        dlg.Content=new ScrollViewer{Content=pane};Refresh(null);await dlg.ShowDialog(this);
    }

    async Task<string?> FillPromptTemplate(Window owner,PromptTemplate item,string chatId){
        var dlg=UtilityWindow("Preview template",650,590);
        var pane=new StackPanel{Spacing=8,Margin=new Thickness(20)};
        pane.Children.Add(EvidenceText((item.ChatId==null?"Scope: manually available in any chat.":"Scope: this chat only.")+" No tools or permissions are granted. Values are not saved to the template."));
        var fields=new Dictionary<string,TextBox>(StringComparer.Ordinal);
        foreach(var key in PromptTemplateLibrary.Variables(item)){
            pane.Children.Add(EvidenceText(key));
            var field=new TextBox{PlaceholderText=key,MaxLength=4000,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxHeight=100};
            fields.Add(key,field);pane.Children.Add(field);
        }
        var preview=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=115,MaxHeight=250};
        var notes=EvidenceText("");
        void Render(){
            try{preview.Text=PromptTemplateLibrary.Render(item,chatId,fields.ToDictionary(p=>p.Key,p=>p.Value.Text,StringComparer.Ordinal));notes.Text="";}
            catch(IOException e){preview.Text="";notes.Text=e.Message;}
        }
        var insert=Button("Append preview to draft",(_,_)=>{
            Render();if(!string.IsNullOrEmpty(preview.Text))dlg.Close(preview.Text);
        });
        foreach(var field in fields.Values)field.TextChanged+=(_,_)=>{Render();insert.IsEnabled=!string.IsNullOrEmpty(preview.Text);};
        Render();insert.IsEnabled=!string.IsNullOrEmpty(preview.Text);
        pane.Children.Add(notes);pane.Children.Add(preview);pane.Children.Add(insert);
        dlg.Content=new ScrollViewer{Content=pane};return await dlg.ShowDialog<string?>(owner);
    }
}
