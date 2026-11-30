using MediaTaxi.Security;

namespace MediaTaxi.Desktop;

internal sealed partial class SettingsPanel
{
    private readonly CredentialDraft credentials = new(new WindowsCredentialStore());
    private void RenderPassword(TableLayoutPanel table,int row,string id)
    {
        var input=new TextBox { UseSystemPasswordChar=true, MaxLength=256, Dock=DockStyle.Fill, AccessibleName="Destination password", Name="destination-password", Text=credentials.Password(id) };
        var status=new Label { AutoSize=true, ForeColor=SystemColors.GrayText, Margin=new Padding(0,2,0,6) };
        void Describe()
        {
            try { status.Text=credentials.Pending(id) ? "Password replacement pending — Save, then Restart." : credentials.Saved(configPath,id) ? "Password saved. Leave blank to keep it unchanged." : "No password saved. Stored in Windows Credential Manager."; }
            catch(IOException) { status.Text="Credential Manager unavailable. Save using the service's Windows account."; }
        }
        void Mark() { document!.Set("destinations:"+id+":credential_revision",Guid.NewGuid().ToString("N")); SetNotice("Unsaved credentials — Save, then Restart to apply."); Describe(); }
        input.TextChanged+=(_,_)=>{ if(input.Text.Length>0) { credentials.Set(id,input.Text); Mark(); } else { credentials.Unset(id); Describe(); } };
        table.Controls.Add(new Label { Text="Password",AutoSize=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleRight },0,row);
        table.Controls.Add(input,1,row); table.SetColumnSpan(input,2);
        table.Controls.Add(status,1,row+1); table.SetColumnSpan(status,2);
        Describe();
    }
}
