using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

internal sealed partial class BatteryWidget
{
    private StripItemsPopup stripItemsPopup;
    private DisplayItem[] stripOrderDraft;
    private string featuredPeripheral;
    private DisplayItem? FeaturedPeripheral()
    {
        var pick=displayItems.LowestPeripheral(lastLevel,BatteryUnavailable(),peripherals,featuredPeripheral);
        featuredPeripheral=pick.HasValue?displayItems.PeripheralKey(pick.Value):null;
        return pick;
    }
    private DisplayItem StripItemAt(int slot)
    {
        var item=displayItems.CompactItems[slot];
        return DisplayItems.PeripheralRow(item)?FeaturedPeripheral()??item:item;
    }
    private string PeripheralSummary(DisplayItem first)
    {
        var lines=new System.Collections.Generic.List<string>();
        foreach(var item in displayItems.PinnedPeripherals)
        {
            var value=SelectedValue(item);
            string text=displayItems.QuickLabel(item)+" · "+displayItems.ModelName(item)+"  "+value.Value;
            if(value.Quiet)text+="（"+value.Detail+"）";
            if(item==first)lines.Insert(0,text);else lines.Add(text);
        }
        return String.Join("\r\n",lines);
    }
    private int stripDragFrom=-1,stripDragTo=-1;
    private Point stripDragOrigin;

    private bool StripMenuOpen { get { return stripItemsPopup!=null && stripItemsPopup.Visible; } }
    private bool ShowStripRemoval { get { return StripMenuOpen && !stripItemsPopup.Ordering; } }
    private bool StripSorting { get { return stripOrderDraft!=null; } }

    private ToolTip stripHint;
    private Size stripHintSize;
    private bool batteryHint;

    private void ShowBatteryHint(WidgetTarget target)
    {
        EnsureStripHint();
        batteryHint=true;
        var area=Screen.FromControl(this).WorkingArea;
        shownCard=BuildBatteryCard((DisplayItem)target.Index,target.Action==WidgetAction.None);
        shownCardScale=Math.Min(scale,Math.Min((area.Width-4f)/shownCard.Width,(area.Height-4f)/shownCard.Height));
        stripHintSize=new Size((int)Math.Ceiling(shownCard.Width*shownCardScale),(int)Math.Ceiling(shownCard.Height*shownCardScale));
        var slot=ScaleSlot(target.Bounds);
        int gap=(int)Math.Ceiling(8*scale);
        int x=Left+slot.Right+gap;
        if(x+stripHintSize.Width>area.Right)x=Left+slot.Left-stripHintSize.Width-gap;
        int y=Top+slot.Top;
        if(x<area.Left)
        {
            x=Left+slot.Left;
            y=Top+slot.Bottom+gap;
            if(y+stripHintSize.Height>area.Bottom)y=Top+slot.Top-stripHintSize.Height-gap;
        }
        x=Math.Max(area.Left,Math.Min(area.Right-stripHintSize.Width,x));
        y=Math.Max(area.Top,Math.Min(area.Bottom-stripHintSize.Height,y));
        stripHint.Show(target.Hint,this,x-Left,y-Top,6500);
    }

    private void EnsureStripHint()
    {
        if(stripHint==null)
        {
            stripHint=new ToolTip {ShowAlways=true,OwnerDraw=true,UseAnimation=false,UseFading=false};
            stripHint.Popup+=delegate(object sender,PopupEventArgs e)
            {
                e.ToolTipSize=stripHintSize;
            };
            stripHint.Draw+=delegate(object sender,DrawToolTipEventArgs e)
            {
                if(batteryHint&&shownCard!=null){shownCard.Paint(e.Graphics,dark,shownCardScale);return;}
                e.Graphics.Clear(dark?Color.FromArgb(49,65,88):Color.FromArgb(238,246,255));
                using(var font=Typography.Heading(12*scale))
                using(var ink=new SolidBrush(VisualStyle.Text(dark)))
                using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap})
                    e.Graphics.DrawString(e.ToolTipText,font,ink,e.Bounds,fmt);
            };
        }
    }
    private void ShowStripHint(WidgetTarget target)
    {
        EnsureStripHint();
        batteryHint=false;
        var area=Screen.FromControl(this).WorkingArea;
        var slot=ScaleSlot(target.Bounds);
        int w=(int)Math.Round(Math.Max(114,target.Hint.Length*13+24)*scale),h=(int)Math.Round(30*scale),gap=(int)Math.Round(7*scale);
        int x=Left+slot.Left+slot.Width/2-w/2,y=Bottom+gap;
        if(CompactLayout().Tail.Width>CompactLayout().Tail.Height)
        {
            x=Right+gap+w<=area.Right?Right+gap:Left-gap-w;
            y=Top+slot.Top+slot.Height/2-h/2;
        }
        else if(y+h>area.Bottom)y=Top-gap-h;
        x=Math.Max(area.Left,Math.Min(area.Right-w,x));
        y=Math.Max(area.Top,Math.Min(area.Bottom-h,y));
        stripHintSize=new Size(w,h);
        stripHint.Show(target.Hint,this,x-Left,y-Top,5000);
    }

    private void ToggleStripItems()
    {
        if (StripMenuOpen) {CloseStripItems();return;}
        if (StripSorting) return;
        CloseDiscoveryTip();
        var popup=new StripItemsPopup(this,scale,dark,()=>displayItems,ApplyStripProfile,RenderWidget);
        stripItemsPopup=popup;
        popup.FormClosed+=delegate
        {
            if (stripItemsPopup==popup) stripItemsPopup=null;
            hoverSince=leaveSince=DateTime.MinValue;
            if (!IsDisposed && !Disposing) {UpdateHoverPolling();RenderWidget();}
        };
        var layout=CompactLayout();
        Rectangle anchor=ScaleSlot(layout.ActionBounds(false));
        anchor.Offset(Location);
        popup.PositionNear(Bounds,anchor,dockArea,layout.Tail.Width<layout.Tail.Height);
        popup.Show(this);
        MarkDiscoverySeen();
        hoverSince=leaveSince=DateTime.MinValue;
        UpdateHoverPolling();RenderWidget();
    }

    private void CloseStripItems()
    {
        if (stripItemsPopup==null || stripItemsPopup.IsDisposed) return;
        stripItemsPopup.Close();
    }

    private bool ApplyStripProfile(DisplayItems profile)
    {
        if (IsDisposed || Disposing || !ApplyDisplayProfile(profile)) return false;
        SetDockLayout(false);SaveSettings();
        return true;
    }

    private void ToggleStripSorting()
    {
        if (!StripSorting)
        {
            if(displayItems.CompactItems.Length<2)return;
            CloseStripItems();
            stripOrderDraft=(DisplayItem[])displayItems.CompactItems.Clone();
            ClearHoverTarget();UpdateHoverPolling();RenderWidget();
            return;
        }
        CancelStripDrag();
        DisplayItems profile=displayItems.ReorderCompact(stripOrderDraft);
        var corner=CurrentCornerChoice();
        int anchor=-1;
        if (dockCorner!=DockCorner.None && corner.Kind==CornerLayoutKind.Automatic && corner.DraggedItem!=null)
            anchor=displayItems.CompactIndex(corner.DraggedItem);
        if (!ApplyDisplayProfile(profile))
        {
            tip.Show(settingsError,this,6,6,1800);
            return;
        }
        if (anchor>=0)
            cornerLayouts[CornerLayoutKey(dockCorner,displayItems.CompactItems.Length)] = new CornerLayoutChoice(CornerLayoutKind.Automatic,0,displayItems.CompactKey(anchor));
        stripOrderDraft=null;
        SetDockLayout(false);SaveSettings();
    }

    private bool CancelStripSorting()
    {
        if (!StripSorting) return false;
        stripOrderDraft=null;CancelStripDrag();UpdateHoverPolling();RenderWidget();
        return true;
    }

    private bool BeginStripInput(MouseEventArgs e,WidgetTarget target)
    {
        if(target.Action==WidgetAction.None && target.ShowTooltip && target.Bounds==CompactLayout().ActionBounds(true))return true;
        if (target.Action==WidgetAction.StripManage || target.Action==WidgetAction.StripSort || target.Action==WidgetAction.StripRemove)
            return ActivateTarget(target);
        if (StripMenuOpen) {CloseStripItems();return true;}
        var layout=CompactLayout();
        var point=WidgetLayout.Logical(e.Location,scale);
        if (layout.Tail.Contains(point)) return true;
        if (!StripSorting) return false;
        stripDragFrom=layout.SlotAt(point);
        if (stripDragFrom>=0) {stripDragOrigin=e.Location;stripDragTo=-1;Capture=true;}
        return true;
    }

    private bool TrackStripDrag(MouseEventArgs e)
    {
        if (!StripSorting || stripDragFrom<0) return false;
        if (stripDragTo<0 && Math.Abs(e.X-stripDragOrigin.X)<4 && Math.Abs(e.Y-stripDragOrigin.Y)<4) return true;
        int index=SortingSlotAt(e.Location);
        if(index!=stripDragTo){stripDragTo=index;RenderWidget();}
        return true;
    }

    private int SortingSlotAt(Point pixels)
    {
        var layout=CompactLayout();var point=WidgetLayout.Logical(pixels,scale);
        for(int i=0;i<stripOrderDraft.Length;i++) if(layout.Slot(i).Contains(point))return i;
        return -1;
    }

    private bool EndStripDrag(MouseEventArgs e)
    {
        if (stripDragFrom<0) return StripSorting;
        if (StripSorting && stripDragTo>=0 && SortingSlotAt(e.Location)>=0)
            stripOrderDraft=StripItemsPopup.MoveItem(stripOrderDraft,stripDragFrom,stripDragTo);
        CancelStripDrag();RenderWidget();
        return true;
    }

    private void CancelStripDrag()
    {
        bool captured=stripDragFrom>=0;
        stripDragFrom=stripDragTo=-1;
        if (captured && IsHandleCreated && Capture) Capture=false;
    }

    private WidgetTarget StripTargetAt(CompactStripLayout layout,PointF point)
    {
        var manage=layout.ActionBounds(false);var sort=layout.ActionBounds(true);
        if (manage.Contains(point)) return new WidgetTarget {Action=WidgetAction.StripManage,Bounds=manage,Hint="添加或移除图标",ShowTooltip=true};
        if (sort.Contains(point))
        {
            if(displayItems.CompactItems.Length<2)return new WidgetTarget {Bounds=sort,Hint="至少两个图标才能排序",ShowTooltip=true};
            return new WidgetTarget {Action=WidgetAction.StripSort,Bounds=sort,Hint=StripSorting?"保存图标顺序":"拖动调整顺序",ShowTooltip=true};
        }
        if (ShowStripRemoval && displayItems.CompactItems.Length>1)
            for(int i=0;i<displayItems.CompactItems.Length;i++)
            {
                var badge=layout.RemoveBounds(i);
                if(badge.Contains(point))return new WidgetTarget {Action=WidgetAction.StripRemove,Index=i,Bounds=badge,Hint="移出"+displayItems.QuickLabel(StripItemAt(i))};
            }
        return new WidgetTarget();
    }

    private Rectangle ScaleSlot(RectangleF slot)
    { return Rectangle.Round(new RectangleF(slot.X*scale,slot.Y*scale,slot.Width*scale,slot.Height*scale)); }

    private Bitmap RenderStripContent(Size size,CompactStripLayout layout,bool interactive)
    {
        var arrangement=interactive?stripOrderDraft:null;
        int ghost=interactive?stripDragTo:-1;
        if (ghost>=0) arrangement=StripItemsPopup.MoveItem(arrangement,stripDragFrom,ghost);
        var painted=DrawStripContent(size,layout,arrangement);
        if (ghost>=0)
        {
            using(var original=painted)
            {
                painted=DrawStripContent(size,layout,arrangement,ghost);
                var slot=ScaleSlot(layout.Slot(ghost));
                using(var graphics=Graphics.FromImage(painted))
                using(var alpha=new ImageAttributes())
                {
                    alpha.SetColorMatrix(new ColorMatrix {Matrix33=.34f});
                    graphics.DrawImage(original,slot,slot.X,slot.Y,slot.Width,slot.Height,GraphicsUnit.Pixel,alpha);
                }
            }
        }
        using(var g=Graphics.FromImage(painted))
        {
            g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
            DrawTailDivider(g,layout);
            DrawStripAction(g,layout,false,dark,interactive&&StripMenuOpen,interactive&&hoverTarget.Action==WidgetAction.StripManage,true);
            DrawStripAction(g,layout,true,dark,interactive&&StripSorting,interactive&&hoverTarget.Action==WidgetAction.StripSort,displayItems.CompactItems.Length>1);
            if(interactive&&PendingDevices>0&&!StripSorting&&!layout.Tail.IsEmpty)
            {
                var rect=layout.ActionBounds(false);
                using(var dot=new SolidBrush(Color.FromArgb(255,85,100)))
                    g.FillEllipse(dot,rect.Right-7,rect.Top,7,7);
            }
            if (interactive && ShowStripRemoval)
                for(int i=0;i<displayItems.CompactItems.Length;i++) DrawRemoveBadge(g,layout.RemoveBounds(i),displayItems.CompactItems.Length>1);
            if (ghost>=0)
            {
                var ring=layout.Slot(ghost);ring.Inflate(-6,-6);
                using(var ink=new Pen(dark?Color.FromArgb(220,239,255):Color.FromArgb(46,102,153),1.7f){DashStyle=DashStyle.Dash})g.DrawEllipse(ink,ring);
            }
            else if (interactive && StripSorting)
                using(var ink=new Pen(dark?Color.FromArgb(130,193,221):Color.FromArgb(91,123,146),1.1f){DashStyle=DashStyle.Dash})
                    for(int i=0;i<stripOrderDraft.Length;i++){var ring=layout.Slot(i);ring.Inflate(-6,-6);g.DrawEllipse(ink,ring);}
        }
        return painted;
    }

    private Bitmap DrawStripContent(Size size,CompactStripLayout layout,DisplayItem[] items,int empty=-1)
    {
        return DockDrawing.Compact(size,scale,dark,lastLevel,BatteryUnavailable(),usage,mouseOpacity,fiveHourOpacity,weeklyOpacity,
            deepSeek,displayItems,sports,peripherals,layout,items,empty,sportsStrip,ShowStripRemoval,FeaturedPeripheral());
    }

    // Keep hit rectangles at their original size. The hover surface is inset to
    // avoid the rounded end cap. For a bent strip follow its last leg.
    internal static void DrawStripAction(Graphics g,CompactStripLayout layout,bool sort,bool dark,bool active,bool hover,bool enabled)
    {
        var rect=layout.ActionBounds(sort);
        if(rect.IsEmpty)return;
        float x=rect.X+rect.Width/2,y=rect.Y+rect.Height/2;
        var ink=dark?Color.FromArgb(239,245,255):Color.FromArgb(42,65,87);
        if(!enabled)ink=dark?Color.FromArgb(144,157,182):Color.FromArgb(127,140,155);
        else if(active||hover)
        {
            float h=Math.Min(19,rect.Height-1);
            using(var shape=Drawing.Rounded(new RectangleF(x-15,y-h/2,30,h),6))
            using(var fill=new SolidBrush(dark?Color.FromArgb(70,156,201,255):Color.FromArgb(65,87,143,204)))g.FillPath(fill,shape);
            ink=dark?Color.FromArgb(171,207,255):Color.FromArgb(26,87,158);
        }
        if(sort&&active)
        {
            StripActionGlyph.Paint(g,new PointF(x,y),StripActionIcon.Done,ink);
            return;
        }
        var saved=g.Save();
        g.TranslateTransform(x,y);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var pen=new Pen(ink,sort?1.65f:1.9f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
        {
            if(!sort)
            {
                pen.Color=dark?Color.FromArgb(115,239,202):Color.FromArgb(0,117,91);
                g.DrawLine(pen,-10,0,-2,0);g.DrawLine(pen,-6,-4,-6,4);
                pen.Color=dark?Color.FromArgb(255,167,162):Color.FromArgb(182,58,66);
                g.DrawLine(pen,2,0,10,0);
            }
            else
            {
                if(layout.Tail.Width>layout.Tail.Height)g.RotateTransform(90);
                g.DrawLines(pen,new[]{new PointF(-7,-3),new PointF(7,-3),new PointF(3.6f,-6.4f)});
                g.DrawLines(pen,new[]{new PointF(7,3),new PointF(-7,3),new PointF(-3.6f,6.4f)});
            }
        }
        g.Restore(saved);
    }

    private void DrawTailDivider(Graphics g,CompactStripLayout layout)
    {
        var rect=layout.Tail;
        if(rect.IsEmpty)return;
        using(var pen=new Pen(dark?Color.FromArgb(112,162,185,206):Color.FromArgb(118,91,118,145),1f))
        {
            if(rect.Width<rect.Height)
            {
                float x=layout.BodyOffset.X>0?rect.Right:rect.Left;
                g.DrawLine(pen,x,rect.Top+8,x,rect.Bottom-8);
            }
            else
            {
                float y=layout.BodyOffset.Y>0?rect.Bottom:rect.Top;
                g.DrawLine(pen,rect.Left+8,y,rect.Right-8,y);
            }
        }
    }

    private static void DrawRemoveBadge(Graphics g,RectangleF rect,bool enabled)
    {
        using(var fill=new SolidBrush(enabled?Color.FromArgb(193,49,70):Color.FromArgb(107,99,116)))g.FillEllipse(fill,rect);
        using(var edge=new Pen(Color.FromArgb(238,169,175),.7f))g.DrawEllipse(edge,rect);
        using(var mark=new Pen(Color.White,1.5f))g.DrawLine(mark,rect.Left+5,rect.Top+rect.Height/2,rect.Right-5,rect.Top+rect.Height/2);
    }
}
