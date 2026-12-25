using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

internal sealed class PeripheralPicker : Form
{
    private readonly ListBox devices=new ListBox { DisplayMember="Text" };
    private readonly Label status=new Label();
    private readonly Button add=new Button { Text="添加所选设备",Enabled=false };
    private readonly Button refresh=new Button { Text="刷新列表" };
    private readonly Font font=Typography.Dialog(9.5f);
    private readonly Func<PeripheralInventory> scan;
    private readonly ISet<string> alreadyAdded;
    internal PeripheralDevice SelectedDevice { get; private set; }

    private sealed class Entry
    {
        internal PeripheralDevice Device;
        public string Text { get; set; }
    }

    internal PeripheralPicker(bool dark,Func<PeripheralInventory> read=null,ISet<string> alreadyAdded=null)
    {
        scan=read??WindowsPeripherals.Scan;
        this.alreadyAdded = alreadyAdded;
        Text="添加外设";
        Font=font;
        StartPosition=FormStartPosition.CenterParent;
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(560,317);
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=MinimizeBox=ShowInTaskbar=false;
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);
        ForeColor=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);
        status.Bounds=new Rectangle(18,14,524,44);
        devices.Bounds=new Rectangle(18,64,524,187);
        devices.IntegralHeight=false;
        devices.BackColor=BackColor;
        devices.ForeColor=ForeColor;
        refresh.Bounds=new Rectangle(18,270,105,30);
        add.Bounds=new Rectangle(300,270,126,30);
        var cancel=new Button {Text="取消",Bounds=new Rectangle(438,270,104,30),DialogResult=DialogResult.Cancel};
        CancelButton=cancel;
        Controls.AddRange(new Control[] {status,devices,add,refresh,cancel});
        Shown+=delegate { RefreshDevices(); };
        refresh.Click+=delegate { RefreshDevices(); };
        devices.SelectedIndexChanged+=delegate {
            var entry=devices.SelectedItem as Entry;
            add.Enabled=refresh.Enabled&&entry!=null&&entry.Device.Connected==true&&entry.Device.Battery.HasValue;
            if(entry!=null)status.Text=add.Enabled?"选择一台设备加入显示项目。":
                entry.Device.Connected==true?entry.Device.Reason??"设备暂未提供电量，请稍后重试。":"请连接设备后刷新列表。";
        };
        add.Click+=delegate
        {
            var entry=devices.SelectedItem as Entry;
            if(entry==null)return;
            SelectedDevice=entry.Device;
            DialogResult=DialogResult.OK;
            Close();
        };
    }

    private void RefreshDevices()
    {
        refresh.Enabled=add.Enabled=false;
        devices.Items.Clear();
        status.Text="正在检查蓝牙、USB 外设和手柄…";
        ThreadPool.QueueUserWorkItem(delegate
        {
            PeripheralInventory inventory=scan();
            try
            {
                if(IsDisposed||!IsHandleCreated)return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if(!IsDisposed)ShowInventory(inventory);
                });
            }
            catch(InvalidOperationException) { }
        });
    }

    private void ShowInventory(PeripheralInventory inventory)
    {
        refresh.Enabled=true;
        if(!inventory.Available) {status.Text="暂时无法读取外设，请检查连接后重试。";return;}
        foreach(var device in inventory.Devices)
        {
            if (alreadyAdded != null && alreadyAdded.Contains(device.Key)) continue;
            var reading=PeripheralReading.Describe(inventory,device.Key,null,DateTime.UtcNow);
            devices.Items.Add(new Entry {Device=device,Text=device.Name+"   ·   "+reading.Status+
                (reading.Battery.HasValue?" · "+reading.Battery.Value+"%":"")+
                (device.Source!=null&&reading.Live?" · "+device.Source:"")});
        }
        status.Text = inventory.Devices.Count == 0 ? "暂无可用外设。请连接后刷新。" :
            devices.Items.Count == 0 ? "已配对的设备均已添加。" : "选择一台设备加入显示项目。";
        if(devices.Items.Count>0)devices.SelectedIndex=0;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if(disposing)font.Dispose();
    }
}
