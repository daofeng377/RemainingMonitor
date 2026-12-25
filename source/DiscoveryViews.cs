using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// The same card is used for a one-shot notice and for inline search results.
internal sealed class DiscoveryCard : Panel
{
    private readonly float scale;
    private readonly bool dark;
    internal readonly Button AddButton,SkipButton;
    internal PeripheralDevice Device;
    internal int Count;
    internal DiscoveryCard(BatteryWidget owner,float scale,bool dark)
    {
        this.scale=scale;this.dark=dark;
        DoubleBuffered=true;
        BackColor=VisualStyle.Surface(dark);
        ForeColor=VisualStyle.Text(dark);
        Size=new Size((int)(252*scale),(int)(99*scale));
        AddButton=ActionButton("添加到小条",10,124,true);
        SkipButton=ActionButton("暂不添加",142,100,false);
        AddButton.Click+=delegate{owner.RespondToDevice(Device,true);};
        SkipButton.Click+=delegate{owner.RespondToDevice(Device,false);};
    }
    private Button ActionButton(string name,int x,int w,bool primary)
    {
        var b=new Button{Text=name,AccessibleName=name,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
            BackColor=primary?Color.FromArgb(98,222,197):VisualStyle.Track(dark),
            ForeColor=primary?Color.FromArgb(13,43,40):ForeColor,UseVisualStyleBackColor=false};
        b.FlatAppearance.BorderSize=0;
        b.SetBounds((int)(x*scale),(int)(56*scale),(int)(w*scale),(int)(32*scale));
        using(var path=Drawing.Rounded(new RectangleF(0,0,b.Width,b.Height),7*scale))b.Region=new Region(path);
        Controls.Add(b);return b;
    }
    internal void Bind(PeripheralDevice device,int count)
    {
        Device=device;Count=count;
        AccessibleName=device==null?"":device.Name+" 电量 "+device.Battery+"%";
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if(Device==null)return;
        var g=e.Graphics;
        var state=g.Save();g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
        var muted=VisualStyle.SecondaryText(dark);
        var glyph=Device.Headset?PeripheralGlyph.Headphones:PeripheralGlyphs.ForName(Device.Name);
        string label=glyph==PeripheralGlyph.Headphones?"耳机":glyph==PeripheralGlyph.Mouse?"鼠标":
            glyph==PeripheralGlyph.Keyboard?"键盘":glyph==PeripheralGlyph.Gamepad?"手柄":"设备";
        int left=glyph==PeripheralGlyph.Unknown?12:43;
        if(left>12)
        {
            float h=glyph==PeripheralGlyph.Keyboard?11:glyph==PeripheralGlyph.Gamepad?15:19;
            PeripheralGlyphs.Paint(g,glyph,muted,22-PeripheralGlyphs.Width(glyph,h)/2,26-h/2,h);
        }
        using(var title=Typography.Heading(11.5f))
        using(var body=Typography.Text(10))
        using(var number=Typography.Number(16))
        using(var ink=new SolidBrush(ForeColor))
        using(var secondary=new SolidBrush(muted))
        using(var accent=new SolidBrush(VisualStyle.ReadingAccent(Drawing.Accent(Device.Battery,false),dark)))
        using(var fmt=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap,LineAlignment=StringAlignment.Center})
        {
            g.DrawString(Device.Name,title,ink,new RectangleF(left,5,190-left,23),fmt);
            g.DrawString("可显示"+label+"电量"+(Count>1?" · 共 "+Count+" 台":""),body,secondary,new RectangleF(left,27,190-left,19),fmt);
            Drawing.PaintFitValue(g,Device.Battery+"%",number,accent,new RectangleF(190,9,52,32),StringAlignment.Far,StringAlignment.Center,true);
        }
        g.Restore(state);
    }
}

internal sealed class DiscoveryTip : Form
{
    private readonly DiscoveryCard card;
    internal PeripheralDevice Device {get{return card.Device;}}
    internal void UpdateDevice(PeripheralDevice device,int count){card.Bind(device,count);}
    internal DiscoveryTip(BatteryWidget owner,float scale,bool dark,PeripheralDevice device,int count)
    {
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None;TopMost=owner.TopMost;
        Text="发现可显示电量的外设";Font=owner.Font;
        card=new DiscoveryCard(owner,scale,dark);
        card.Bind(device,count);Controls.Add(card);
        ClientSize=card.Size;
        using(var path=Drawing.Rounded(new RectangleF(0,0,Width,Height),12*scale))Region=new Region(path);
    }
    protected override bool ShowWithoutActivation {get{return true;}}
    internal void Place(Rectangle area,Rectangle work)
    {
        int x=area.Right-Width,y=area.Bottom+7;
        if(y+Height>work.Bottom)
        {
            y=area.Top-Height-7;
            if(y<work.Top){x=area.Left-Width-7>=work.Left?area.Left-Width-7:area.Right+7;y=area.Top;}
        }
        Location=new Point(Math.Max(work.Left,Math.Min(x,work.Right-Width)),Math.Max(work.Top,Math.Min(y,work.Bottom-Height)));
    }
}

internal sealed partial class StripItemsPopup
{
    private BatteryWidget host;
    private HeaderButton search;
    private DiscoveryCard discoveryCard;
    private Label discoveryStatus;
    private readonly Timer searchSpin=new Timer{Interval=60};
    private DateTime statusUntil;
    private Rectangle lastStrip,lastAnchor,lastWork;
    private bool lastHorizontal;
    private int discoveryY;
    private bool manualView,discoveryDark;
    private Panel unavailable;
    private PeripheralInventory displayedInventory;
    private int LayoutUnavailable(int y)
    {
        if(unavailable==null)return y;
        var inventory=manualView&&!Ordering&&!naming?host.ManualResults:null;
        unavailable.Visible=false;
        if(inventory==null)return y;
        var missing=inventory.Devices.FindAll(d=>d.Connected==true&&!d.Battery.HasValue);
        if(missing.Count==0)return y;
        if(displayedInventory!=inventory){
            displayedInventory=inventory;
            while(unavailable.Controls.Count>0)unavailable.Controls[0].Dispose();
            var heading=new Label{Text="已连接，暂时没有电量数据",ForeColor=periodKey.ForeColor,
                Bounds=Pixels(4,1,222,23),TextAlign=ContentAlignment.MiddleLeft};
            unavailable.Controls.Add(heading);
            int offset=26;
            foreach(var device in missing){
                string reason=device.Reason??"设备未报告电量，请唤醒设备后重新搜索。";
                var name=new Label{Text=device.Name,AutoEllipsis=true,UseMnemonic=false,Bounds=Pixels(4,offset,143,24),TextAlign=ContentAlignment.MiddleLeft};
                var more=new Button{Text="查看原因 ›",Cursor=Cursors.Hand,FlatStyle=FlatStyle.Flat,ForeColor=periodKey.ForeColor,
                    Bounds=Pixels(147,offset,82,25),AccessibleName="查看"+device.Name+"未显示电量的原因"};
                more.FlatAppearance.BorderSize=0;
                more.FlatAppearance.MouseOverBackColor=selection;
                more.Click+=delegate{hints.Show(reason,more,0,more.Height,6500);};
                hints.SetToolTip(more,reason);hints.SetToolTip(name,device.Name+" · "+reason);
                unavailable.Controls.Add(name);unavailable.Controls.Add(more);
                offset+=28;
            }
            unavailable.Controls.Add(new Label{Text="未添加的设备不会定时查询",ForeColor=periodKey.ForeColor,
                Bounds=Pixels(4,offset,224,22),TextAlign=ContentAlignment.MiddleLeft});
        }
        int room=lastWork.IsEmpty?132:(int)(lastWork.Height/scale)-y-16;
        int height=Math.Min(Math.Max(48,room),Math.Min(132,50+28*missing.Count));
        unavailable.Bounds=Pixels(9,y,250,height);
        unavailable.Visible=true;
        return y+height;
    }

    private void SetupDiscovery(bool dark)
    {
        host=widget as BatteryWidget;
        if(host==null)return;
        search=new HeaderButton(StripActionIcon.Refresh,scale){AccessibleName="搜索可用外设",BackColor=BackColor,ForeColor=periodKey.ForeColor,Cursor=Cursors.Hand};
        search.FlatAppearance.MouseOverBackColor=selection;
        hints.SetToolTip(search,"搜索可用外设");
        discoveryDark=dark;
        unavailable=new Panel{AutoScroll=true,Visible=false,BackColor=VisualStyle.Surface(dark)};
        Controls.Add(unavailable);
        search.Click+=delegate{FlushPending();FinishName(true);naming=false;manualView=true;host.SearchDevices(true);};
        discoveryCard=new DiscoveryCard(host,scale,dark);
        using(var path=Drawing.Rounded(new RectangleF(0,0,discoveryCard.Width,discoveryCard.Height),10*scale))
            discoveryCard.Region=new Region(path);
        discoveryStatus=new Label{ForeColor=periodKey.ForeColor,TextAlign=ContentAlignment.MiddleRight,AutoEllipsis=true};
        Controls.AddRange(new Control[]{search,discoveryStatus,discoveryCard});
        searchSpin.Tick+=delegate{
            if(host.DiscoveryBusy){search.Angle=(search.Angle+25)%360;search.Invalidate();}
            else if(DateTime.UtcNow>=statusUntil){searchSpin.Stop();discoveryStatus.Text="";}
        };
    }
    private void SetDiscoveryVisible(bool show)
    {
        search.Visible=discoveryStatus.Visible=show;
        discoveryCard.Visible=show&&host.PendingDevices>0;
    }
    private int LayoutDiscovery(int y)
    {
        discoveryY=y+3;
        SetDiscoveryVisible(true);
        search.Bounds=Pixels(52,y+7,26,25);
        search.Enabled=!host.DiscoveryBusy&&editing==null;
        discoveryStatus.Bounds=Pixels(80,y+6,177,26);
        bool busy=host.DiscoveryBusy;
        search.Angle=busy?search.Angle:0;
        search.Invalidate();
        discoveryStatus.Text=busy?"正在搜索…":host.DiscoveryMessage??(host.PendingDevices==0?"":"发现 "+host.PendingDevices+" 台可添加设备");
        if(!busy&&manualView&&host.PendingDevices==0&&host.ManualResults!=null&&host.ManualResults.Devices.Exists(d=>d.Connected==true&&!d.Battery.HasValue))
            discoveryStatus.Text="部分设备暂无电量";
        statusUntil=DateTime.UtcNow.AddSeconds(3);
        searchSpin.Enabled=busy||host.DiscoveryMessage!=null;
        y+=36;
        if(host.PendingDevices>0)
        {
            discoveryCard.Location=Pixels(8,y,0,0).Location;
            discoveryCard.Bind(host.SuggestedDevice,host.PendingDevices);
            discoveryCard.Enabled=!busy;
            if(Visible)host.MarkDiscoverySeen();
            y+=104;
        }
        return y;
    }
    internal void DiscoveryChanged()
    {
        if(IsDisposed||Disposing||Ordering||editing!=null||period.DroppedDown)return;
        DisplayRows();
    }
    private void PaintDiscoveryHeader(Graphics g)
    {
        if(host==null||Ordering)return;
        var state=g.Save();
        g.ScaleTransform(scale,scale);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var pen=new Pen(selection))g.DrawLine(pen,10,discoveryY,258,discoveryY);
        using(var font=Typography.Heading(12))
        using(var brush=new SolidBrush(periodKey.ForeColor))
            Drawing.PaintFitValue(g,"外设",font,brush,new RectangleF(12,discoveryY+3,34,26),StringAlignment.Near,StringAlignment.Center,true);
        if(host.PendingDevices>0)
            using(var dot=new SolidBrush(Color.FromArgb(255,85,100)))g.FillEllipse(dot,40,discoveryY+7,6,6);
        g.Restore(state);
    }
}
