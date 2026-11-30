using MediaTaxi.Desktop;
using System.Runtime.InteropServices;
using System.Reflection.PortableExecutable;

namespace MediaTaxi.Windows.Tests;

public sealed class BrandingTests
{
    [Theory]
    [InlineData(96,24,24,16)]
    [InlineData(120,30,32,20)]
    [InlineData(144,36,40,24)]
    [InlineData(192,48,48,32)]
    public async Task FooterScalesWithEightPixelGapAndKeepsButtonsAccessible(int dpi,int pixels,int source,int iconSize)
    {
        Assert.Equal(source,BrandAssets.MarkResolution(dpi));
        using var mark=BrandAssets.LoadMark(dpi); Assert.Equal(source,mark.Width);
        using var icon=BrandAssets.LoadIcon(iconSize); Assert.Equal(iconSize,icon.Width);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            using var form=new Form { AutoScaleMode=AutoScaleMode.None, ClientSize=new Size(BrandAssets.Pixels(800,dpi),BrandAssets.Pixels(550,dpi)), Location=new Point(-3000,-3000),StartPosition=FormStartPosition.Manual,ShowInTaskbar=false,Font=new Font("Segoe UI",9*dpi/96f) };
            using var footer=new ApplicationFooter(()=>Task.CompletedTask,()=>Task.CompletedTask,()=>Task.CompletedTask,()=>Task.CompletedTask);
            footer.Height=BrandAssets.Pixels(40,dpi);form.Controls.Add(footer);
            IEnumerable<Control> All(Control parent)=>parent.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(All(c)));
            form.Shown+=(_,_)=>
            {
                try
                {
                    footer.UpdateBrandingDpi(dpi);footer.RefreshStatus("Running",90000,true,false,true);
                    form.PerformLayout();Application.DoEvents();
                    var picture=All(footer).OfType<PictureBox>().Single();var state=All(footer).OfType<Label>().Single(l=>l.AccessibleName=="Runtime status");
                    Assert.Equal(new Size(pixels,pixels),picture.Size);Assert.Equal(BrandAssets.Pixels(8,dpi),state.Left-picture.Right);
                    Assert.InRange(Math.Abs(picture.Top*2+picture.Height-picture.Parent!.ClientSize.Height),0,2);
                    Assert.False(picture.TabStop);Assert.Equal(PictureBoxSizeMode.Zoom,picture.SizeMode);
                    var buttons=All(footer).OfType<Button>().ToArray();Assert.Equal(new[]{"Save","Reload","Restart","Exit"},buttons.Select(b=>b.Text));
                    Assert.All(buttons,b=>Assert.True(b.Visible && b.Right<=b.Parent!.ClientSize.Width));
                    Assert.True(footer.Width>=footer.Controls.Cast<Control>().Max(c=>c.Right));
                    done.TrySetResult();
                }
                catch(Exception ex){done.TrySetException(ex);}
                finally{form.Close();}
            };
            Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));thread.Join(3000);
    }

    [Fact]
    public void BothExecutablesContainTheApprovedIconResource()
    {
        foreach(var name in new[]{"MediaTaxi.exe","MediaTaxi.Service.exe"})
        {
            var path=Path.Combine(AppContext.BaseDirectory,name); Assert.True(File.Exists(path),path);
            var small=new IntPtr[1];var large=new IntPtr[1];
            try
            {
                Assert.InRange(ExtractIconEx(path,0,large,small,1),1u,2u);
                Assert.NotEqual(IntPtr.Zero,small[0]);Assert.NotEqual(IntPtr.Zero,large[0]);
                // Compare raw resources: GDI's frame selection/alpha rendering can differ
                // between extracting an executable icon and loading the same ICO stream.
                using var approved=typeof(BrandAssets).Assembly.GetManifestResourceStream("MediaTaxi.Branding.media-taxi.ico")!;
                using var buffer=new MemoryStream();approved.CopyTo(buffer);var ico=buffer.ToArray();
                using var peStream=File.OpenRead(path);using var pe=new PEReader(peStream);
                var resource=pe.GetSectionData(pe.PEHeaders.PEHeader!.ResourceTableDirectory.RelativeVirtualAddress).GetContent().ToArray();
                int Entry(int directory,int? id=null)
                {
                    var count=BitConverter.ToUInt16(resource,directory+12)+BitConverter.ToUInt16(resource,directory+14);
                    for(var i=0;i<count;i++) { var offset=directory+16+i*8; if(id is null || BitConverter.ToUInt32(resource,offset)==id) return (int)(BitConverter.ToUInt32(resource,offset+4)&0x7fffffff); }
                    throw new InvalidDataException("Missing executable icon resource.");
                }
                byte[] Data(int type,int? id=null)
                {
                    var data=Entry(Entry(Entry(0,type),id));
                    return pe.GetSectionData(BitConverter.ToInt32(resource,data)).GetContent(0,BitConverter.ToInt32(resource,data+4)).ToArray();
                }
                var group=Data(14);var frames=BitConverter.ToUInt16(ico,4);Assert.Equal(frames,BitConverter.ToUInt16(group,4));
                for(var i=0;i<frames;i++)
                {
                    var length=BitConverter.ToInt32(ico,6+i*16+8);var offset=BitConverter.ToInt32(ico,6+i*16+12);
                    var id=BitConverter.ToUInt16(group,6+i*14+12);
                    Assert.Equal(ico.AsSpan(offset,length).ToArray(),Data(3,id));
                }
            }
            finally{foreach(var handle in small.Concat(large).Where(h=>h!=IntPtr.Zero))DestroyIcon(handle);}
        }
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern uint ExtractIconEx(string path,int index,IntPtr[] large,IntPtr[] small,uint count);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
}
