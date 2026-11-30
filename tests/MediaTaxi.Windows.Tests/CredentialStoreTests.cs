using MediaTaxi.Security;

namespace MediaTaxi.Windows.Tests;

public sealed class CredentialStoreTests
{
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
