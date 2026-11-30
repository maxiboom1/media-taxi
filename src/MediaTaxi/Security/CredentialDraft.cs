using MediaTaxi.Configuration;

namespace MediaTaxi.Security;

/// <summary>Secrets stay out of the INI draft. Roll back protected writes if INI publication fails.</summary>
public sealed class CredentialDraft(ICredentialStore store)
{
    private readonly Dictionary<string,string?> pending = new(StringComparer.OrdinalIgnoreCase);
    public void Set(string id,string? password) { pending[id]=password; }
    public bool Pending(string id) => pending.ContainsKey(id);
    public bool Clearing(string id) => pending.TryGetValue(id,out var value) && value is null;
    public string Password(string id) => pending.GetValueOrDefault(id) ?? "";
    public void Clear() => pending.Clear();
    public void Unset(string id) => pending.Remove(id);
    public bool Saved(string config,string id) => store.Read(WindowsCredentialStore.Target(config,id)) is not null;
    public TaxiOptions Save(IniDocument document)
    {
        var options=document.Validate(); var ids=document.DestinationIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var destination in options.Destinations.Where(d=>d.UseCustomCredentials))
        {
            var secret=pending.TryGetValue(destination.Id,out var edited) ? edited is null ? null : new DestinationSecret(destination.Username,edited) : store.Read(WindowsCredentialStore.Target(document.Path,destination.Id));
            if(secret is null || !secret.Username.Equals(destination.Username,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Enter a password for each enabled custom-credential destination; changing its username requires re-entering the password.");
        }
        var applied=new List<(string Target,DestinationSecret? Before)>();
        try
        {
            foreach(var removed in new IniDocument(document.Path).DestinationIds.Where(id=>!ids.Contains(id)))
            { var target=WindowsCredentialStore.Target(document.Path,removed); var before=store.Read(target); if(before is not null) { applied.Add((target,before)); store.Delete(target); } }
            foreach(var (id,password) in pending.Where(p=>ids.Contains(p.Key)))
            {
                var target=WindowsCredentialStore.Target(document.Path,id); var previous=store.Read(target);
                applied.Add((target,previous));
                if(password is null) store.Delete(target);
                else
                {
                    var username=document.Get("destinations:"+id+":username").Trim();
                    if(username.Length==0) throw new InvalidDataException("Enter a destination username before saving a password.");
                    store.Write(target,new(username,password));
                }
            }
            var saved=document.Save(); pending.Clear(); return saved;
        }
        catch
        {
            foreach(var (target,before) in applied.AsEnumerable().Reverse()) { if(before is null) store.Delete(target); else store.Write(target,before); }
            throw;
        }
    }
}
