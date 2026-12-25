using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal enum StripActionIcon { Rename, OrderedList, Done, Refresh }

internal static class StripActionGlyph
{
    internal static void Paint(Graphics g, PointF center, StripActionIcon icon, Color color)
    {
        var state=g.Save();
        g.TranslateTransform(center.X-8,center.Y-8);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using (var pen=new Pen(color,1.5f) {StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
        {
            switch (icon)
            {
                case StripActionIcon.Refresh:
                    pen.Width=1.65f;
                    g.DrawArc(pen,2,2,12,12,12,309);
                    g.DrawLines(pen,new[]{new PointF(12.9f,.2f),new PointF(12.9f,4.7f),new PointF(8.5f,4.7f)});
                    break;
                case StripActionIcon.Rename:
                    g.DrawPolygon(pen,new[]{new PointF(2,14),new PointF(3,10),new PointF(11,2),new PointF(14,5),new PointF(6,13)});
                    g.DrawLine(pen,9,4,12,7);
                    break;
                case StripActionIcon.OrderedList:
                    g.DrawLines(pen,new[]{new PointF(2,3),new PointF(4,2),new PointF(4,6)});
                    g.DrawLines(pen,new[]{new PointF(2,10),new PointF(4,9),new PointF(5,11),new PointF(2,14),new PointF(5,14)});
                    g.DrawLine(pen,8,4,15,4);g.DrawLine(pen,8,12,15,12);
                    break;
                default:
                    g.DrawLines(pen,new[]{new PointF(2,8),new PointF(6,12),new PointF(14,3)});
                    break;
            }
        }
        g.Restore(state);
    }
}

internal sealed partial class StripItemsPopup : Form
{
    private sealed class NameLabel : Label
    {
        internal string Model;
        internal PeripheralDevice Result;
        internal bool Dark;
        internal PeripheralGlyph Kind;
        internal Color Secondary;
        internal float Zoom;
        internal NameLabel()
        { SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick | ControlStyles.Selectable,true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if(String.IsNullOrEmpty(Model)){base.OnPaint(e);return;}
            var g=e.Graphics;var state=g.Save();
            g.ScaleTransform(Zoom,Zoom);g.SmoothingMode=SmoothingMode.AntiAlias;
            float width=Width/Zoom,mid=Height/(2*Zoom);
            float h=Kind==PeripheralGlyph.Keyboard?10:Kind==PeripheralGlyph.Gamepad?13:Kind==PeripheralGlyph.Mouse?17:15;
            if(Kind!=PeripheralGlyph.Unknown)
                PeripheralGlyphs.Paint(g,Kind,ForeColor,11-PeripheralGlyphs.Width(Kind,h)/2,mid-h/2,h);
            using(var title=Typography.Heading(12))
            using(var small=Typography.Text(10.5f))
            using(var accent=new SolidBrush(ForeColor))
            using(var muted=new SolidBrush(Secondary))
            using(var fmt=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap,LineAlignment=StringAlignment.Center})
            {
                if(Result!=null){
                    g.DrawString(Model,title,accent,new RectangleF(28,0,width-85,mid+2),fmt);
                    g.DrawString(Result.Source??"系统电量",small,muted,new RectangleF(28,mid,width-32,mid),fmt);
                    using(var level=new SolidBrush(VisualStyle.ReadingAccent(Drawing.Accent(Result.Battery,false),Dark)))
                        Drawing.PaintFitValue(g,Result.Battery+"%",title,level,new RectangleF(width-54,0,53,mid*2),StringAlignment.Far,StringAlignment.Center,true);
                }else{
                    float nameWidth=Math.Min(width-94,Math.Max(61,g.MeasureString(Text,title).Width+4));
                    g.DrawString(Text,title,accent,new RectangleF(28,0,nameWidth,2*mid),fmt);
                    g.DrawString(Model,small,muted,new RectangleF(28+nameWidth,0,Math.Max(1,width-28-nameWidth),2*mid),fmt);
                }
            }
            g.Restore(state);
        }
    }

    // Keep the native dropdown, keyboard handling and accessibility. Paint its closed face in the popup theme.
    private sealed class PeriodSelector : ComboBox
    {
        private readonly float scale;
        internal PeriodSelector(float scale)
        {
            this.scale=scale;
            DropDownStyle=ComboBoxStyle.DropDownList;
            FlatStyle=FlatStyle.Flat;
            DrawMode=DrawMode.OwnerDrawFixed;
            ItemHeight=(int)Math.Round(20*scale);
            AccessibleName="小条上的额度周期";
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            SelectedIndexChanged+=delegate{Invalidate();};
            GotFocus+=delegate{Invalidate();};
            LostFocus+=delegate{Invalidate();};
            DropDownClosed+=delegate{Invalidate();};
        }

        private void Caption(Graphics g,string text,Rectangle bounds,Color ink)
        {
            bounds.Inflate(-(int)(7*scale),0);
            TextRenderer.DrawText(g,text,Font,bounds,ink,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
                TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index<0) return;
            Color color=(e.State & DrawItemState.Selected)!=0?BackColor:Parent.BackColor;
            using (var brush=new SolidBrush(color)) e.Graphics.FillRectangle(brush,e.Bounds);
            Caption(e.Graphics,GetItemText(Items[e.Index]),e.Bounds,ForeColor);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Color ink=Enabled?ForeColor:((StripItemsPopup)Parent).periodKey.ForeColor;
            using(var shape=Drawing.Rounded(new RectangleF(1,1,Width-2,Height-2),6*scale))
            using(var fill=new SolidBrush(Enabled?BackColor:Parent.BackColor))
            using(var border=new Pen(Color.FromArgb(Focused?144:50,ink)))
            {
                g.FillPath(fill,shape);g.DrawPath(border,shape);
            }
            float x=Width-12*scale,y=Height/2f;
            using(var pen=new Pen(ink,1.2f*scale){LineJoin=LineJoin.Round})
                g.DrawLines(pen,new[]{new PointF(x-3*scale,y-scale),new PointF(x,y+2*scale),new PointF(x+3*scale,y-scale)});
            Caption(g,Text,new Rectangle(0,0,Width-(int)(15*scale),Height),ink);
        }
    }

    private sealed class HeaderButton : Button
    {
        internal StripActionIcon Glyph;
        internal int Angle;
        private readonly float scale;
        internal HeaderButton(StripActionIcon glyph,float scale)
        {Glyph=glyph;this.scale=scale;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;}
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var state=e.Graphics.Save();e.Graphics.ScaleTransform(scale,scale);
            if(Angle!=0)
            {
                float x=Width/(2*scale),y=Height/(2*scale);
                e.Graphics.TranslateTransform(x,y);e.Graphics.RotateTransform(Angle);e.Graphics.TranslateTransform(-x,-y);
            }
            StripActionGlyph.Paint(e.Graphics,new PointF(Width/(2*scale),Height/(2*scale)),Glyph,ForeColor);
            e.Graphics.Restore(state);
        }
    }

    private sealed class Row
    {
        internal DisplayItem Item;
        internal CheckBox Visible;
        internal NameLabel Name;
        internal Button Grip;
    }

    private readonly Form widget;
    private readonly Func<DisplayItems> read;
    private readonly Func<DisplayItems,bool> save;
    private readonly Action stateChanged;
    private readonly float scale;
    private readonly Font body=Typography.Dialog(9.5f), title=Typography.Dialog(10,true);
    private readonly Color selection;
    private readonly ToolTip hints=new ToolTip {InitialDelay=450};
    private readonly Timer clickTimer=new Timer {Interval=SystemInformation.DoubleClickTime+25};
    private readonly Dictionary<DisplayItem,Row> rows=new Dictionary<DisplayItem,Row>();
    private readonly HeaderButton rename, sort;
    private readonly TextBox editor=new TextBox {BorderStyle=BorderStyle.FixedSingle,MaxLength=64,Visible=false};
    private readonly Panel marker=new Panel {Visible=false};
    private readonly Label feedback=new Label {AutoEllipsis=true};
    private readonly Label count=new Label {TextAlign=ContentAlignment.MiddleRight};
    private readonly Label periodKey=new Label {TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
    private readonly PeriodSelector period;
    private DisplayItem[] draft;
    private Row editing, clicked, grabbed;
    private int target=-1;
    private bool naming;

    internal bool Ordering { get { return draft!=null; } }

    internal StripItemsPopup(Form widget,float scale,bool dark,Func<DisplayItems> read,Func<DisplayItems,bool> save,Action stateChanged)
    {
        this.widget=widget;this.scale=scale;this.read=read;this.save=save;this.stateChanged=stateChanged;
        Text="显示项目";
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        ShowInTaskbar=false;
        Font=body;
        TopMost=widget.TopMost;
        BackColor=VisualStyle.Face(dark);
        ForeColor=VisualStyle.Text(dark);
        selection=VisualStyle.Track(dark);
        rename=new HeaderButton(StripActionIcon.Rename,scale){AccessibleName="命名", ForeColor=ForeColor,BackColor=BackColor};
        sort=new HeaderButton(StripActionIcon.OrderedList,scale){AccessibleName="排序",ForeColor=ForeColor,BackColor=BackColor};
        var heading=new Label {Text="显示项目",Font=title,Bounds=Pixels(10,6,98,26),TextAlign=ContentAlignment.MiddleLeft};
        count.Bounds=Pixels(110,6,88,26);
        count.ForeColor=periodKey.ForeColor=dark?Color.FromArgb(175,197,220):Color.FromArgb(70,94,119);
        rename.Bounds=Pixels(207,6,25,24);sort.Bounds=Pixels(235,6,25,24);
        period=new PeriodSelector(scale){ForeColor=ForeColor,BackColor=selection};
        period.Items.AddRange(new object[]{"双周期","仅 5 小时","仅 7 天"});
        period.DropDown+=delegate{FlushPending();};
        period.DropDownClosed+=delegate{if(!Disposing&&!IsDisposed)DiscoveryChanged();};
        period.SelectionChangeCommitted+=delegate
        {
            if (!period.Enabled || period.SelectedIndex<0) return;
            var before=read();
            var after=before.SetQuota((CodexStripMode)period.SelectedIndex);
            bool saved=ReferenceEquals(before,after)||save(after.ReorderMenu(before.QuickMenu()));
            DisplayRows();
            if (!saved) periodKey.Text="周期未能保存，已恢复原设置";
        };
        hints.SetToolTip(rename,"命名");hints.SetToolTip(sort,"排序");
        rename.Click+=delegate{FlushPending();FinishName(true);naming=!naming;DisplayRows();};
        sort.Click+=delegate{ChangeOrderMode(true);};
        editor.ForeColor=ForeColor;editor.BackColor=BackColor;
        editor.LostFocus+=delegate{FinishName(true);};
        clickTimer.Tick+=delegate{FlushPending();};
        marker.BackColor=dark?Color.FromArgb(146,220,247):Color.FromArgb(40,121,157);
        foreach (var item in read().MenuItems()) AddRow(item);
        Controls.AddRange(new Control[]{heading,rename,sort,editor,marker,feedback,count,period,periodKey});
        SetupDiscovery(dark);
        DisplayRows();
        Deactivate+=delegate
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke((MethodInvoker)delegate
            {
                if (!IsDisposed && Visible && !period.DroppedDown && !ContainsFocus && !widget.ContainsFocus && ActiveForm!=widget) Close();
            });
        };
    }

    private Rectangle Pixels(int x,int y,int width,int height)
    {return new Rectangle((int)Math.Round(x*scale),(int)Math.Round(y*scale),(int)Math.Round(width*scale),(int)Math.Round(height*scale));}

    internal void PositionNear(Rectangle strip,Rectangle anchor,Rectangle work,bool horizontal)
    {
        lastStrip=strip;lastAnchor=anchor;lastWork=work;lastHorizontal=horizontal;
        int gap=Math.Max(3,(int)Math.Round(6*scale));
        int x,y;
        bool roomBelow=work.Bottom-strip.Bottom>=Height+gap;
        bool roomAbove=strip.Top-work.Top>=Height+gap;
        if (horizontal && (roomBelow || roomAbove))
        {
            x=anchor.Right-Width;
            y=roomBelow?strip.Bottom+gap:strip.Top-Height-gap;
        }
        else if (strip.Left-work.Left>=Width+gap || work.Right-strip.Right>=Width+gap)
        {
            x=strip.Left-work.Left>=Width+gap?strip.Left-Width-gap:strip.Right+gap;
            y=anchor.Bottom-Height;
        }
        else
        {
            x=anchor.Right-Width;
            y=roomBelow?strip.Bottom+gap:strip.Top-Height-gap;
        }
        Location=new Point(Math.Max(work.Left,Math.Min(x,work.Right-Width)),Math.Max(work.Top,Math.Min(y,work.Bottom-Height)));
    }

    private void AddRow(DisplayItem item)
    {
        var row=new Row {Item=item,Visible=new CheckBox {AutoCheck=false},Name=new NameLabel {AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,TabStop=true},
            Grip=new Button {Text="⋮",FlatStyle=FlatStyle.Flat,Visible=false,Cursor=Cursors.SizeNS}};
        row.Grip.FlatAppearance.BorderSize=0;
        row.Visible.Click+=delegate{FlushPending();Toggle(row);};
        row.Name.MouseClick+=delegate(object sender,MouseEventArgs e)
        {
            if (e.Button!=MouseButtons.Left || e.Clicks>1 || Ordering) return;
            if (naming) BeginName(row);
            else {FlushPending();clicked=row;clickTimer.Start();}
        };
        row.Name.MouseDoubleClick+=delegate(object sender,MouseEventArgs e){if(e.Button==MouseButtons.Left)BeginName(row);};
        row.Name.KeyDown+=delegate(object sender,KeyEventArgs e)
        {
            if (e.KeyCode==Keys.F2) {BeginName(row);e.SuppressKeyPress=true;}
            else if (e.KeyCode==Keys.Enter || e.KeyCode==Keys.Space) {if(naming)BeginName(row);else Toggle(row);e.SuppressKeyPress=true;}
        };
        row.Grip.MouseDown+=delegate(object sender,MouseEventArgs e)
        {if(Ordering && e.Button==MouseButtons.Left){grabbed=row;row.Grip.Capture=true;}};
        row.Grip.MouseMove+=delegate(object sender,MouseEventArgs e)
        {if(grabbed==row)PreviewRow(PointToClient(row.Grip.PointToScreen(e.Location)));};
        row.Grip.MouseUp+=delegate{if(grabbed==row){int drop=target;ClearGuide();if(drop>=0)MoveRow(row,drop);}};
        row.Grip.MouseCaptureChanged+=delegate{if(grabbed==row&&!row.Grip.Capture)ClearGuide();};
        row.Grip.KeyDown+=delegate(object sender,KeyEventArgs e)
        {
            if (!Ordering || (e.KeyCode!=Keys.Up && e.KeyCode!=Keys.Down)) return;
            MoveRow(row,Array.IndexOf(draft,row.Item)+(e.KeyCode==Keys.Up?-1:1));e.SuppressKeyPress=true;
        };
        rows.Add(item,row);
        Controls.AddRange(new Control[]{row.Visible,row.Name,row.Grip});
    }

    internal void DisplayRows()
    {
        var profile=read();
        var items=draft??profile.QuickMenu();
        foreach(var item in items)if(!rows.ContainsKey(item))AddRow(item);
        count.Text=profile.CompactItems.Length+" 个图标";
        int y=37;
        period.Visible=periodKey.Visible=!Ordering;
        period.SelectedIndex=(int)profile.QuotaMode;
        period.Enabled=!Ordering&&!naming&&editing==null&&profile.Placement(DisplayItem.CodexQuota)==ItemPlacement.Strip;
        periodKey.Text=naming?"点一下项目名称即可改名":profile.Placement(DisplayItem.CodexQuota)!=ItemPlacement.Strip?
            "已隐藏，勾选后恢复查询":
            profile.QuotaMode==CodexStripMode.Both?"上半圈 5 小时　下半圈 7 天":
            profile.QuotaMode==CodexStripMode.FiveHour?"整圈显示 5 小时余量":"整圈显示 7 天余量";
        int sectionStart=Array.FindLastIndex(items,item=>!DisplayItems.PeripheralRow(item))+1;
        if(discoveryCard!=null&&Ordering)SetDiscoveryVisible(false);
        for(int i=0;i<items.Length;i++)
        {
            if(!Ordering&&discoveryCard!=null&&i==sectionStart)y=LayoutDiscovery(y);
            var row=rows[items[i]];string name=profile.QuickLabel(row.Item);
            row.Name.Model=DisplayItems.PeripheralRow(row.Item)?profile.ModelName(row.Item):null;
            row.Name.Result=null;
            if(manualView&&!naming&&!Ordering&&host.ManualResults!=null&&row.Name.Model!=null&&profile.Shows(row.Item)){
                string key=row.Item==DisplayItem.Battery?DisplayItems.BuiltInMouseKey:profile.DeviceKey(row.Item);
                row.Name.Result=host.ManualResults.Devices.Find(d=>d.Key==key&&d.Connected==true&&d.Battery.HasValue);
                row.Name.Dark=discoveryDark;
            }
            row.Name.Kind=row.Name.Model==null?PeripheralGlyph.Unknown:profile.DeviceGlyph(row.Item);
            row.Name.Secondary=periodKey.ForeColor;row.Name.Zoom=scale;row.Name.Invalidate();
            string full=String.IsNullOrEmpty(row.Name.Model)?name:name+" · "+row.Name.Model;
            bool quota=row.Item==DisplayItem.CodexQuota&&!Ordering;
            row.Visible.Checked=profile.Placement(row.Item)==ItemPlacement.Strip;
            row.Visible.Enabled=!Ordering&&(!row.Visible.Checked||profile.CanRemoveFromStrip(row.Item));
            row.Visible.Bounds=Pixels(9,y+2,22,25);row.Visible.AccessibleName="显示并更新"+full;
            row.Name.Bounds=Pixels(34,y,quota?123:Ordering?191:225,30);
            row.Name.Text=name;row.Name.BackColor=naming?selection:BackColor;
            row.Name.Cursor=Ordering?Cursors.Default:Cursors.Hand;
            row.Name.AccessibleName=full;hints.SetToolTip(row.Name,full+" · 单击切换显示和更新，双击改名");
            row.Grip.Bounds=Pixels(231,y+2,27,25);row.Grip.AccessibleName="移动"+name;row.Grip.Visible=Ordering;
            if (quota)
            {
                period.Bounds=Pixels(159,y,99,30);
                period.Top=row.Name.Top+(row.Name.Height-period.Height)/2;
                periodKey.Bounds=Pixels(34,y+29,226,21);
                y+=23;
            }
            if(row.Name.Result!=null){
                row.Visible.Bounds=Pixels(9,y+9,22,25);
                row.Name.Bounds=Pixels(34,y,225,42);
                y+=14;
            }
            y+=31;
        }
        if(!Ordering&&sectionStart==items.Length&&discoveryCard!=null)y=LayoutDiscovery(y);
        y=LayoutUnavailable(y);
        sort.Glyph=Ordering?StripActionIcon.Done:StripActionIcon.OrderedList;
        sort.AccessibleName=Ordering?"保存排序":"排序";
        hints.SetToolTip(sort,sort.AccessibleName);
        sort.Invalidate();rename.Enabled=!Ordering;rename.BackColor=naming?selection:BackColor;
        feedback.Visible=Ordering;
        feedback.Bounds=Pixels(10,y+1,248,21);
        feedback.Text="拖动右侧手柄在组内排序，再点 ✓。";
        ClientSize=Pixels(0,0,268,y+(Ordering?31:8)).Size;
        if(!lastWork.IsEmpty)PositionNear(lastStrip,lastAnchor,lastWork,lastHorizontal);
        Invalidate();
    }

    private void Toggle(Row row)
    {
        if (Ordering || !row.Visible.Enabled) return;
        SetOnStrip(row.Item,!row.Visible.Checked);
    }

    internal void SetOnStrip(DisplayItem item,bool visible)
    {
        FlushPending();
        var before=read();
        item=DisplayItems.MenuKey(item);
        if (Ordering || !rows.ContainsKey(item)) return;
        var after=before.SetOnStrip(item,visible);
        if (!ReferenceEquals(before,after) && !save(after.ReorderMenu(before.QuickMenu()))) {periodKey.Text="显示项目未能保存";return;}
        DisplayRows();
    }

    private void FlushPending()
    {
        clickTimer.Stop();var row=clicked;clicked=null;
        if(row!=null)Toggle(row);
    }

    private void BeginName(Row row)
    {
        if (Ordering || editing==row) return;
        if (clicked==row) {clickTimer.Stop();clicked=null;} else FlushPending();
        FinishName(true);naming=false;editing=row;
        editor.Bounds=row.Name.Bounds;editor.AccessibleName="项目名称";editor.Text=read().QuickLabel(row.Item);
        editor.Visible=true;editor.BringToFront();DisplayRows();editor.Focus();editor.SelectAll();
    }

    private void FinishName(bool keep)
    {
        var row=editing;if(row==null)return;
        editing=null;string name=editor.Text.Trim();editor.Hide();
        if(keep && name.Length>0 && name!=read().QuickLabel(row.Item))
        {
            if (!save(read().Rename(row.Item,name))) {DisplayRows();periodKey.Text="项目名称未能保存";return;}
        }
        DisplayRows();
    }

    private void ChangeOrderMode(bool keep)
    {
        FlushPending();FinishName(true);naming=false;ClearGuide();
        if (!Ordering) draft=read().QuickMenu();
        else
        {
            if (keep && !save(read().ReorderMenu(draft))) {feedback.Text="清单顺序未能保存";return;}
            draft=null;
        }
        DisplayRows();stateChanged();
    }

    private void PreviewRow(Point p)
    {
        target=-1;
        if(p.X>=0&&p.X<ClientSize.Width)
            for(int i=0;i<draft.Length;i++)
            {
                var row=rows[draft[i]].Name.Bounds;
                if(p.Y>=row.Top && p.Y<row.Bottom){target=i;break;}
            }
        if(target>=0&&DisplayItems.PeripheralRow(draft[target])!=DisplayItems.PeripheralRow(grabbed.Item))target=-1;
        marker.Visible=target>=0;
        if (target<0) return;
        int y=37+target*31+(Array.IndexOf(draft,grabbed.Item)<target?29:0);
        marker.Bounds=Pixels(7,y,253,2);marker.BringToFront();
    }

    private void ClearGuide()
    {
        var row=grabbed;grabbed=null;target=-1;marker.Hide();
        if(row!=null&&row.Grip.Capture)row.Grip.Capture=false;
    }

    internal static DisplayItem[] MoveItem(DisplayItem[] order,int from,int to)
    {
        var moved=new List<DisplayItem>(order);var item=moved[from];moved.RemoveAt(from);moved.Insert(to,item);return moved.ToArray();
    }

    private void MoveRow(Row row,int index)
    {
        if (index<0 || index>=draft.Length) return;
        if(DisplayItems.PeripheralRow(row.Item)!=DisplayItems.PeripheralRow(draft[index]))return;
        draft=MoveItem(draft,Array.IndexOf(draft,row.Item),index);DisplayRows();row.Grip.Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if (period.DroppedDown) return base.ProcessCmdKey(ref msg,keyData);
        if (editing!=null && (keyData==Keys.Escape || keyData==Keys.Enter)) {var row=editing;FinishName(keyData==Keys.Enter);row.Name.Focus();return true;}
        if (keyData==Keys.Escape)
        {
            if (Ordering) ChangeOrderMode(false);
            else if(naming){naming=false;DisplayRows();}
            else Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {FlushPending();FinishName(true);base.OnFormClosing(e);}

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using(var border=new Pen(selection))e.Graphics.DrawRectangle(border,0,0,ClientSize.Width-1,ClientSize.Height-1);
        using(var divider=new Pen(selection)) e.Graphics.DrawLine(divider,10*scale,34*scale,258*scale,34*scale);
        PaintDiscoveryHeader(e.Graphics);
    }

    protected override void Dispose(bool disposing)
    {if(disposing){searchSpin.Dispose();clickTimer.Dispose();hints.Dispose();body.Dispose();title.Dispose();}base.Dispose(disposing);}
}
