using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Obj=System.Collections.Generic.Dictionary<string,object>;

// Use the shipping Dashboard and its controls, with a detached dispatcher and no service calls.
sealed partial class Dashboard {
    internal void OpenVersionPage(){
        snapshot=new Obj{{"version",Pretty(FileVersionInfo.GetVersionInfo(UpdateAgent).FileVersion)},
            {"session","closed"},{"jobs",new object[0]},{"settings",new Obj()}};
        Navigate("Updates");
    }
    internal UniformGrid[] ChoicesForTest(){return new[]{updateSource,updatePolicy};}
    internal bool ChangedForTest(){return updateDirty&&savePolicy.IsEnabled&&!checkVersion.IsEnabled;}
}
partial class States {
    static void UpdateChecks(){
        var panel=new Dashboard(false);
        w=panel.Window;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-16000;w.Top=-16000;
        w.ShowActivated=false;w.ShowInTaskbar=false;w.Show();
        panel.OpenVersionPage();w.UpdateLayout();
        MouseMove(null,"Activate,AbsoluteMove");
        Check(w.Title.Contains(" v") && ((Button)w.FindName("Updates")).Content.ToString().Contains(" v"),"version text");
        Save("version");
        foreach(var row in panel.ChoicesForTest()){
            foreach(var b in row.Children.OfType<RadioButton>().Reverse()){
                Exercise(b);
                Check(row.Children.OfType<RadioButton>().Count(x=>x.IsChecked==true)==1 && b.IsChecked==true,"single policy");
                Check(panel.ChangedForTest(),"save enabled");
                if((string)b.Tag=="rm")Save("resource-manager");
            }
        }
        w.Close();
    }
}
