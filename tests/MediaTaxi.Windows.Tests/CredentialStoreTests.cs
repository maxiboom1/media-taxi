using MediaTaxi.Security;
using MediaTaxi.Configuration;

namespace MediaTaxi.Windows.Tests;

public sealed class CredentialStoreTests
{
    [Fact]
    public void SavedDestinationRemovalDeletesItsRealWindowsCredentialAndKeepsTheOther()
    {
        var root=Path.Combine(Path.GetTempPath(),"taxi-remove-credential-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var config=Path.Combine(root,"taxi.ini"); File.Copy(Path.Combine(AppContext.BaseDirectory,"media-taxi.example.ini"),config);
        var doc=new IniDocument(config);var kept=doc.DestinationIds.First();var removed=doc.AddDestination();doc.Save();
        var store=new WindowsCredentialStore();var target=WindowsCredentialStore.Target(config,removed);var other=WindowsCredentialStore.Target(config,kept);
        try
        {
            store.Write(target,new("abekas","test-remove"));store.Write(other,new("abekas","test-keep"));
            doc.Set("destinations:"+removed+":name","Renamed disabled destination");new CredentialDraft(store).Save(doc);Assert.NotNull(store.Read(target));
            doc.RemoveDestination(removed);Assert.NotNull(store.Read(target));
            new CredentialDraft(store).Save(doc);
            Assert.Null(store.Read(target));Assert.Equal("test-keep",store.Read(other)!.Password);
        }
        finally { store.Delete(target);store.Delete(other);Directory.Delete(root,true); }
    }
    [Fact]
    public void ProtectedStoreRoundTripsUnicodeAndClearWithoutExposingSecretInToString()
    {
        var store=new WindowsCredentialStore(); var target="MediaTaxi/Test/"+Guid.NewGuid().ToString("N");
        try
        {
            Assert.Null(store.Read(target)); store.Write(target,new("abekas","unit-סיסמה-123"));
            var secret=store.Read(target)!; Assert.Equal("abekas",secret.Username);Assert.Equal("unit-סיסמה-123",secret.Password);Assert.DoesNotContain(secret.Password,secret.ToString());
            store.Delete(target); Assert.Null(store.Read(target));
        }
        finally {store.Delete(target);}
    }
}
