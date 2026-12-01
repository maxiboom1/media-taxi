using MediaTaxi.Desktop;
using MediaTaxi.Diagnostics;

namespace MediaTaxi.Windows.Tests;

public sealed class SettingsLayoutTests
{
    [Fact]
    public void ExitVerificationDoesNotRequireOpeningAServiceProcessHandle()
    {
        using var current=System.Diagnostics.Process.GetCurrentProcess();
        Assert.False(ServiceProcess.WaitForExit(current.Id,TimeSpan.Zero));
        Assert.True(ServiceProcess.WaitForExit(int.MaxValue,TimeSpan.FromSeconds(1)));
    }
    [Fact]
    public void ServiceProcessQueryWorksWithoutAManagementConnection()
    {
        using var controller = new System.ServiceProcess.ServiceController("EventLog");
        using var process = ServiceProcess.Find(controller);
        if (controller.Status == System.ServiceProcess.ServiceControllerStatus.Running) Assert.NotNull(process);
    }
    [Fact]
    public void RegisteredConfigurationIsReadWithoutLosingSpacesAndUnrelatedRegistrationsAreRejected()
    {
        Assert.Null(ServiceRegistration.ParseConfiguration(null));
        Assert.Equal(@"C:\Broadcast Tools\MediaTaxi\operator.ini",ServiceRegistration.ParseConfiguration("\"C:\\Broadcast Tools\\MediaTaxi\\MediaTaxi.Service.exe\" --config \"C:\\Broadcast Tools\\MediaTaxi\\operator.ini\" --service-name \"MediaTaxi\""));
        Assert.Throws<InvalidDataException>(()=>ServiceRegistration.ParseConfiguration("\"C:\\Other.exe\" --config \"C:\\other.ini\""));
    }
    [Fact]
    public async Task WorkersAndDestinationsDoNotShowScrollbarsWhenAllControlsFit()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var root = Path.Combine(Path.GetTempPath(),"taxi-settings-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            using var form = new Form { Size = new Size(1100,720), Font = new Font("Segoe UI",9), ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2000,-2000) };
            var panel = new SettingsPanel(Path.Combine(root,"media-taxi.ini"),new ActivityFeed()); form.Controls.Add(panel);
            IEnumerable<Control> All(Control parent) => parent.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(All(c)));
            form.Shown += async (_,_) =>
            {
                try
                {
                    await panel.ReloadAsync();
                    var categories = All(panel).OfType<ListBox>().Single();
                    categories.SelectedItem="Folders"; form.PerformLayout(); Application.DoEvents();
                    var watch = All(panel).OfType<TextBox>().Single(c=>c.Name=="folders:watch");
                    var originalWatch = watch.Text;
                    var duplicates = All(panel).OfType<TextBox>().Single(c=>c.Name=="folders:duplicates");
                    watch.Text=Path.Combine(root,"custom-watch");
                    Assert.Equal(Path.Combine(root,"custom-watch","Duplicates"),duplicates.Text);
                    duplicates.Text=Path.Combine(root,"receipts");watch.Text=Path.Combine(root,"another-watch");
                    Assert.Equal(Path.Combine(root,"receipts"),duplicates.Text);
                    // Return to the template Watch before save so its nested Done/Failed paths stay valid.
                    watch.Text=originalWatch;
                    categories.SelectedItem="Workers"; form.PerformLayout(); Application.DoEvents();
                    var fields = All(panel).OfType<Panel>().Single(c=>c.AccessibleName=="Settings fields");
                    Assert.False(fields.VerticalScroll.Visible);
                    Assert.Contains(All(panel),c=>c.Name=="media:threads" && c.Visible);
                    categories.SelectedItem="UI"; form.PerformLayout(); Application.DoEvents();
                    Assert.Contains(All(panel).OfType<CheckBox>(),c=>c.Name=="ui:animation_enabled" && c.Checked && c.Text=="Animate dashboard logo");
                    var duration=All(panel).OfType<TextBox>().Single(c=>c.Name=="ui:duration_seconds");
                    Assert.Equal("4",duration.Text); duration.Text="6";
                    Assert.Equal("25",All(panel).OfType<TextBox>().Single(c=>c.Name=="ui:end_intensity").Text);
                    Assert.True(panel.IsDirty); Assert.True(await panel.SaveAsync()); Assert.True(panel.RestartRequired);
                    Assert.Equal(6,MediaTaxi.Configuration.OptionsLoader.Load(Path.Combine(root,"media-taxi.ini")).Ui.DurationSeconds);
                    categories.SelectedItem="Destinations"; form.PerformLayout(); Application.DoEvents();
                    foreach (TabPage destination in All(panel).OfType<DestinationTabs>().Single().TabPages)
                    {
                        ((TabControl)destination.Parent!).SelectedTab = destination; form.PerformLayout(); Application.DoEvents();
                        Assert.All(All(panel).OfType<Panel>().Where(p=>p.Visible),p=>Assert.False(p.VerticalScroll.Visible));
                    }
                    Assert.Single(All(panel).OfType<DestinationTabs>());
                    Assert.All(All(panel).OfType<TextBox>().Where(t=>t.Name=="destination-password"),t=>{Assert.True(t.UseSystemPasswordChar);Assert.Empty(t.Text);});
                    Assert.DoesNotContain(All(panel).OfType<Button>(),b=>b.Text=="Remove Destination");
                    Assert.DoesNotContain(All(panel).OfType<Button>(),b=>b.AccessibleName=="Clear destination password");
                    Assert.DoesNotContain(All(panel).OfType<CheckBox>(),b=>b.Name.EndsWith(":use_custom_credentials",StringComparison.Ordinal));
                    completion.TrySetResult();
                }
                catch(Exception ex) { completion.TrySetException(ex); }
                finally { form.Close(); }
            };
            try { Application.Run(form); } finally { Directory.Delete(root,true); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10)); thread.Join(3000);
    }
}
