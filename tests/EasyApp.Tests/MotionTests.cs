using System.Threading;
using System.Windows.Controls;
using System.Windows.Data;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>Reduce motion (Shared/EasyApp.Theme/Motion.cs).</summary>
public class MotionTests
{
    [Fact]
    public void Update_TurnsReducedOn_AndNotifiesBindings()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                // Same binding the Files progress bar uses: {Binding Path=(theme:Motion.Reduced)}.
                var probe = new TextBlock();
                probe.SetBinding(TextBlock.TagProperty, new Binding
                {
                    Path = new System.Windows.PropertyPath("(0)", typeof(Motion).GetProperty(nameof(Motion.Reduced))!),
                });
                Motion.Update(true);
                Assert.True(Motion.Reduced);
                Assert.Equal(true, probe.Tag);
                Motion.Update(false);
                Assert.Equal(!Motion.WindowsAnimations, Motion.Reduced);
                Assert.Equal(Motion.Reduced, probe.Tag);

                // The Files progress bar style loads and its sliding part goes still when reduced.
                var bar = new ProgressBar { IsIndeterminate = true };
                // Own copy: the shared FilesHost.Resources belongs to whichever test thread loaded it first.
                bar.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("/EasyFile.Core;component/Themes/Styles.xaml", UriKind.Relative) });
                bar.Measure(new System.Windows.Size(200, 10));
                var part = (Border)bar.Template.FindName("Indeterminate", bar);
                Motion.Update(true);
                Assert.Null(part.OpacityMask);
                Motion.Update(false);
                if (Motion.WindowsAnimations) Assert.NotNull(part.OpacityMask);
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw error;
    }
}
