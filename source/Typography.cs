using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;

// Shared roles keep visible type and layout measurements in agreement.
internal static class Typography
{
    private static readonly HashSet<string> Installed=Families();
    internal static readonly string TextFamily=Choose("Noto Sans SC","Microsoft YaHei UI","Segoe UI");
    internal static readonly string HeadingFamily=Choose("Noto Sans SC Medium","Noto Sans SC","Microsoft YaHei UI");
    internal static readonly string NumberFamily=Choose("Segoe UI Variable Display Semib","Segoe UI Semibold","Segoe UI");
    internal static readonly string LatinFamily=Choose("Segoe UI Variable Text","Segoe UI","Arial");
    internal static readonly string LatinMediumFamily=Choose("Segoe UI Variable Text Semibold","Segoe UI Semibold","Segoe UI");
    private static HashSet<string> Families()
    {
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using(var collection=new InstalledFontCollection())
            foreach(FontFamily family in collection.Families)names.Add(family.Name);
        return names;
    }
    private static string Choose(params string[] names)
    {foreach(string name in names)if(Installed.Contains(name))return name;return FontFamily.GenericSansSerif.Name;}
    internal static Font Text(float size) {return new Font(TextFamily,size,FontStyle.Regular,GraphicsUnit.Pixel);}
    internal static Font Heading(float size) {return new Font(HeadingFamily,size,FontStyle.Regular,GraphicsUnit.Pixel);}
    internal static Font Number(float size,bool strong=true)
    {return new Font(strong?NumberFamily:LatinFamily,size,FontStyle.Regular,GraphicsUnit.Pixel);}
    internal static Font Latin(float size,bool medium=false)
    {return new Font(medium?LatinMediumFamily:LatinFamily,size,FontStyle.Regular,GraphicsUnit.Pixel);}
    internal static Font Dialog(float points,bool heading=false)
    {return new Font(heading?HeadingFamily:TextFamily,points,FontStyle.Regular,GraphicsUnit.Point);}
    internal static string Description()
    {return "中文："+TextFamily+"；标题："+HeadingFamily+"；数字："+NumberFamily+"；辅助文字："+LatinFamily;}
}
