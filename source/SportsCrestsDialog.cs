using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class SportsCrestsDialog : Form
{
    internal const string SourceUrl="https://www.premierleague.com/en/news/4726407/all-20-premier-league-clubs-badges-explained";
    private readonly List<Image> images=new List<Image>();
    private readonly Font body=Typography.Dialog(9.5f);
    private readonly Color surface;

    internal SportsCrestsDialog(bool dark)
    {
        Text="队徽版本";AccessibleName=Text;Font=body;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;ClientSize=new Size(482,256);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);
        ForeColor=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);
        surface=dark?Color.FromArgb(33,43,59):Color.FromArgb(234,241,250);
        Controls.Add(new Label {Text="球队",Bounds=new Rectangle(17,15,108,20)});
        Controls.Add(new Label {Text="组件内置",Bounds=new Rectangle(125,15,66,20)});
        Controls.Add(new Label {Text="官方图鉴",Bounds=new Rectangle(198,15,66,20)});
        Controls.Add(new Label {Text="版本信息",Bounds=new Rectangle(272,15,192,20)});
        using(var stream=typeof(SportsCrestsDialog).Assembly.GetManifestResourceStream("RemainingMonitor.PremierLeagueLogos.crest-audit-catalog.jpg"))
        using(var catalog=stream==null?null:Image.FromStream(stream))
        {
            AddClub("纽卡斯尔联","new",catalog,new Rectangle(20,443,84,94),42,"已发布新徽\r\n球衣从 2027/28 赛季使用");
            AddClub("托特纳姆热刺","tot",catalog,new Rectangle(403,442,90,95),118,"新版主徽移除了英文队名");
        }
        var source=new LinkLabel {Text="查看英超官方队徽图鉴",Bounds=new Rectangle(20,211,260,25),LinkColor=dark?Color.FromArgb(132,199,248):Color.FromArgb(26,91,143)};
        source.LinkClicked+=delegate
        {
            try{Process.Start(new ProcessStartInfo(SourceUrl){UseShellExecute=true});}
            catch(System.ComponentModel.Win32Exception){MessageBox.Show(this,"无法打开默认浏览器。",Text,MessageBoxButtons.OK,MessageBoxIcon.Information);}
        };
        var close=new Button {Text="关闭",Bounds=new Rectangle(382,206,80,30),DialogResult=DialogResult.Cancel};
        Controls.AddRange(new Control[]{source,close});
        CancelButton=close;
    }

    private void AddClub(string team,string code,Image catalog,Rectangle crop,int y,string version)
    {
        var panel=new Panel {Bounds=new Rectangle(16,y,450,67),BackColor=surface};
        panel.Controls.Add(new Label {Text=team,Bounds=new Rectangle(8,22,105,29)});
        using(var stream=typeof(SportsCrestsDialog).Assembly.GetManifestResourceStream("RemainingMonitor.PremierLeagueLogos."+code+".png"))
        using(var image=stream==null?null:Image.FromStream(stream))
            panel.Controls.Add(Badge(110,team+"组件内置队徽",image,image==null?Rectangle.Empty:new Rectangle(Point.Empty,image.Size),true));
        panel.Controls.Add(Badge(183,team+"官方图鉴队徽",catalog,crop,false));
        panel.Controls.Add(new Label {Text=version,Bounds=new Rectangle(256,15,189,42)});
        Controls.Add(panel);
    }

    private PictureBox Badge(int x,string label,Image picture,Rectangle source,bool plain)
    {
        var box=new PictureBox {Bounds=new Rectangle(x,7,55,53),AccessibleName=label,SizeMode=PictureBoxSizeMode.CenterImage};
        if(picture==null)return box;
        var bitmap=new Bitmap(54,52);
        using(var g=Graphics.FromImage(bitmap))
        {
            g.Clear(plain?Color.FromArgb(219,228,240):surface);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(picture,plain?new Rectangle(5,4,44,44):new Rectangle(2,1,50,50),source,GraphicsUnit.Pixel);
        }
        images.Add(bitmap);box.Image=bitmap;return box;
    }

    protected override void Dispose(bool disposing)
    { base.Dispose(disposing);if(disposing){foreach(var image in images)image.Dispose();body.Dispose();} }
}
