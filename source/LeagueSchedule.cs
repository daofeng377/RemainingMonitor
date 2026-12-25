using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;

internal sealed class SportsLeague
{
    internal static readonly SportsLeague Nba = new SportsLeague("NBA", "DAL", "独行侠", false);
    internal static readonly SportsLeague PremierLeague = new SportsLeague("英超", "MAN", "曼联", true);
#if DUAL_SPORTS
    internal static readonly bool Dual = true;
#else
    internal static readonly bool Dual = false;
#endif
#if PREMIER_LEAGUE_TRIAL
    internal static readonly SportsLeague Active = PremierLeague;
#else
    internal static readonly SportsLeague Active = Nba;
#endif

    internal readonly string Name, TrackedCode, TrackedName;
    internal readonly bool IsFootball;
    internal string ItemName { get { return IsFootball ? Name + " · " + TrackedName : Name + " 赛事"; } }
    internal string ScheduleName { get { return Name + " 赛程"; } }

    private SportsLeague(string name, string trackedCode, string trackedName, bool isFootball)
    {
        Name = name;
        TrackedCode = trackedCode;
        TrackedName = trackedName;
        IsFootball = isFootball;
    }

    internal SportsLeague WithTeam(SportsTeam team)
    {
        return team==null||team.Code==TrackedCode?this:new SportsLeague(Name,team.Code,team.Name,IsFootball);
    }

    internal string TeamLabel(string code, string feedName)
    {
        return IsFootball ? PremierLeagueReader.TeamLabel(code, feedName) : NbaTeamNames.Label(code, feedName);
    }
}

internal enum MatchOutcome { Unknown, Win, Loss, Draw }

internal sealed class LeagueGame
{
    internal SportsLeague League = SportsLeague.Nba;
    internal string Id, Home, Away, HomeScore, AwayScore, State, Clock, Status;
    internal string HomeName, AwayName;
    internal DateTimeOffset Start;
    internal int Period;
    internal bool TimeValid;
    internal bool HasFinalScore
    {
        get { int home,away; return Int32.TryParse(HomeScore,out home) && Int32.TryParse(AwayScore,out away) && home>=0 && away>=0; }
    }
    internal bool IsFinal
    {
        get
        {
            if (State != "post" || !HasFinalScore) return false;
            if (League.IsFootball) return Status == "STATUS_FULL_TIME" || Status == "STATUS_FINAL";
            return String.IsNullOrEmpty(Status) || Status.StartsWith("STATUS_FINAL", StringComparison.OrdinalIgnoreCase);
        }
    }
    internal MatchOutcome TrackedOutcome
    {
        get
        {
            if (!HasTrackedTeam || !IsFinal || String.IsNullOrEmpty(Opponent) || Home == Away)
                return MatchOutcome.Unknown;
            int home, away;
            Int32.TryParse(HomeScore, out home);
            Int32.TryParse(AwayScore, out away);
            if (home == away) return League.IsFootball ? MatchOutcome.Draw : MatchOutcome.Unknown;
            bool won = TrackedAtHome ? home > away : away > home;
            return won ? MatchOutcome.Win : MatchOutcome.Loss;
        }
    }
    internal bool TrackedAtHome { get { return Home == League.TrackedCode; } }
    internal bool HasTrackedTeam { get { return TrackedAtHome || Away == League.TrackedCode; } }
    internal string Opponent { get { return TrackedAtHome ? Away : Home; } }
    internal string OpponentLabel { get { return League.IsFootball ? TeamLabel(Opponent) : Opponent; } }
    internal string TrackedScore { get { return TrackedAtHome ? HomeScore + ":" + AwayScore : AwayScore + ":" + HomeScore; } }
    internal string TeamLabel(string code) { return League.TeamLabel(code, code == Home ? HomeName : code == Away ? AwayName : null); }
    internal DateTime Beijing { get { return Start.ToOffset(TimeSpan.FromHours(8)).DateTime; } }
}
internal sealed class MatchRefresh
{
    private string finalChecked;
    internal int After(LeagueSnapshot value,DateTimeOffset now)
    {
        if(value.Error!=null)return 60;
        if(value.Live)return 30;
        var ended=value.Today!=null&&value.Today.IsFinal?value.Today:value.Previous;
        int seconds=UntilKickoff(value,now);
        if(ended!=null&&ended.IsFinal&&ended.TimeValid&&ended.Start<=now&&ended.Start>now.AddHours(-8))
        {
            string score=ended.Id+"|"+ended.Start.UtcDateTime.Ticks+"|"+ended.HomeScore+"|"+ended.AwayScore;
            if(score!=finalChecked){finalChecked=score;return Math.Min(seconds,300);}
        }
        return seconds;
    }
    internal static int UntilKickoff(LeagueSnapshot value,DateTimeOffset now)
    {
        double left=Double.MaxValue;
        foreach(var game in new[]{value.Today,value.Next})
        {
            if(game==null||game.State!="pre"||!game.TimeValid)continue;
            double due=(game.Start-now).TotalSeconds;
            if(due>=-10800)left=Math.Min(left,due);
        }
        if(left==Double.MaxValue)return 300;
        if(left<=0)return 30;
        int step=left>86400?10800:left>3600?1800:left>900?300:60;
        int boundary=left>86400?86400:left>3600?3600:left>900?900:0;
        return Math.Max(1,Math.Min(step,(int)Math.Ceiling(left-boundary)));
    }
}

internal sealed class LeagueSnapshot
{
    internal SportsLeague League = SportsLeague.Nba;
    internal LeagueGame Today, Next, Previous, Recommended;
    internal byte[] TrackedLogo, RecommendedLogo, TodayOpponentLogo, NextOpponentLogo, PreviousOpponentLogo;
    internal string RecommendedTeam;
    internal string Error;
    internal bool Pending;
    internal DateTimeOffset Updated;
    internal static LeagueSnapshot Recent(LeagueSnapshot previous,string error,bool pending,SportsLeague league=null)
    {
        var value=new LeagueSnapshot {Error=error,Pending=pending,League=previous!=null?previous.League:league??SportsLeague.Nba};
        if(previous!=null)
        {
            value.Updated=previous.Updated;value.Today=previous.Today;value.Next=previous.Next;value.Recommended=previous.Recommended;
            value.Previous=previous.Previous;value.PreviousOpponentLogo=previous.PreviousOpponentLogo;
            value.TrackedLogo=previous.TrackedLogo;value.RecommendedLogo=previous.RecommendedLogo;
            value.RecommendedTeam=previous.RecommendedTeam;
            value.TodayOpponentLogo=previous.TodayOpponentLogo;value.NextOpponentLogo=previous.NextOpponentLogo;
        }
        return value;
    }
    internal bool Active { get { return Error == null && Today != null && (Today.State == "in" || Today.State == "pre"); } }
    internal bool Live { get { return Error == null && ((Today != null && Today.State == "in") || Recommended != null); } }
    internal string Summary()
    {
        if (Error != null) return League.Name + " 数据暂不可用";
        string team=League.TrackedName;
        string current=Today==null?team+"今日无赛":
            team+" vs "+Today.OpponentLabel+"，北京时间 "+(Today.TimeValid?Today.Beijing.ToString("M月d日 HH:mm"):"待定")+
            ((Today.State=="in"||Today.State=="post")&&Today.HasFinalScore?"，比分 "+Today.TrackedScore:"");
        string outcome=Today==null?"":Today.TrackedOutcome==MatchOutcome.Win?"，"+team+"获胜":
            Today.TrackedOutcome==MatchOutcome.Loss?"，"+team+"失利":Today.TrackedOutcome==MatchOutcome.Draw?"，平局":"";
        return current+outcome+(Next==null?"":"，下场"+team+" vs "+Next.OpponentLabel+"，北京时间 "+(Next.TimeValid?Next.Beijing.ToString("M月d日 HH:mm"):"待定"))+
            (Recommended==null?"":"，正在比赛推荐 "+Recommended.Home+" vs "+Recommended.Away);
    }

}
internal static class LeagueDrawing
{
    internal static float LayoutLeft(Graphics g,int? battery,DateTime displayedDate,string mouseStatus)
    {
        float batteryRight,dateLeft;
        using(Font digits=Typography.Number(48))
        using(Font percent=Typography.Latin(16))
        using(Font date=Typography.Heading(13))
        using(Font status=Typography.Text(9.5f))
        using(StringFormat format=new StringFormat(StringFormat.GenericTypographic))
        {
            format.FormatFlags|=StringFormatFlags.NoWrap;
            batteryRight=Drawing.ExpandedBatteryNumberLeft+g.MeasureString(battery.HasValue?battery.Value.ToString(CultureInfo.InvariantCulture):"—",digits,PointF.Empty,format).Width;
            if(battery.HasValue)batteryRight+=3+g.MeasureString("%",percent,PointF.Empty,format).Width;
            if(!String.IsNullOrEmpty(mouseStatus))batteryRight=Math.Max(batteryRight,20+g.MeasureString(mouseStatus,status).Width);
            dateLeft=380-g.MeasureString(displayedDate.ToString("M月d日",CultureInfo.InvariantCulture),date).Width;
        }
        return (batteryRight+dateLeft-160)/2;
    }
    internal static bool ShowsRecommendation(LeagueSnapshot snapshot)
    { return snapshot != null && snapshot.Error == null && snapshot.Recommended != null && snapshot.Today != null && !snapshot.Active; }

    internal static string GameClock(LeagueGame game)
    {
        if (game.League.IsFootball)
            return game.Status == "STATUS_HALFTIME" ? "中场" : String.IsNullOrWhiteSpace(game.Clock) ? "—" : game.Clock;
        return (game.Period > 4 ? "加时" + (game.Period - 4) : "Q" + game.Period) + " " + game.Clock;
    }

    internal static string HoverText(LeagueSnapshot snapshot)
    {
        string summary = snapshot.Summary();
        return snapshot.Error == null && snapshot.Today != null && snapshot.Today.State == "in"
            ? summary + "\r\n比赛进度 " + GameClock(snapshot.Today) : summary;
    }

    internal static void Paint(Graphics g,LeagueSnapshot s,bool dark,double opacity,int? battery=100,DateTime? displayedDate=null,string mouseStatus=null,bool framed=false,
        List<WidgetTarget> framedBadges=null)
    {
        if (framedBadges != null) framedBadges.Clear();
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        GraphicsState state=g.Save();
        try
        {
            if (framed) g.SetClip(WidgetLayout.ScheduleContent, CombineMode.Intersect);
            else g.TranslateTransform(LayoutLeft(g,battery,displayedDate??DateTime.Now,mouseStatus)-150,0);
            PaintLayout(g,s,dark,opacity,framed,framed ? framedBadges : null);
        }
        finally {g.Restore(state);}
        // Recommendations belong below the date, outside the centered matchup block.
        if(ShowsRecommendation(s))
        {
            Color blue=Color.FromArgb((int)(255*Drawing.ColorOpacity(opacity)),dark?Color.FromArgb(81,185,244):Color.FromArgb(27,120,184));
            DrawTeamLogo(g,s.RecommendedLogo,framed ? new RectangleF(320,61,10,10) : new RectangleF(313,61,16,16),blue,false,
                s.Recommended.TeamLabel(s.RecommendedTeam),framed ? framedBadges : null);
            using(Font font=Typography.Text(9.5f))
            using(SolidBrush ink=new SolidBrush(blue))
            using(StringFormat center=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center })
                g.DrawString("推荐",font,ink,new RectangleF(332,framed?59:62,44,14),center);
        }
    }

    private static RectangleF TextRow(bool framed, float y, float height)
    { return new RectangleF(framed ? 241 : 248, y, framed ? 59 : 62, height); }

    private static void PaintLayout(Graphics g,LeagueSnapshot s,bool dark,double opacity,bool framed,List<WidgetTarget> badges)
    {
        int alpha=(int)(255*Drawing.ColorOpacity(opacity));
        Color gray=framed
            ? Color.FromArgb(alpha,dark?Color.FromArgb(140,153,174):VisualStyle.SecondaryText(false))
            : Color.FromArgb((int)(alpha*.55),dark?Color.FromArgb(132,143,160):Color.FromArgb(130,140,155));
        Color blue=Color.FromArgb(alpha,dark?Color.FromArgb(81,185,244):Color.FromArgb(27,120,184));
        using(Font label=Typography.Text(framed?9:9.5f))
        using(Font date=Typography.Text(framed?9:10))
        using(Font importantNumber=Typography.Number(framed?13.5f:14.5f))
        using(Font smallNumber=Typography.Latin(10.5f))
        using(SolidBrush muted=new SolidBrush(gray))
        using(SolidBrush bright=new SolidBrush(blue))
        using(StringFormat center=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap })
        {
            if(s==null || s.Error!=null)
            {
                SportsLeague league = s == null ? SportsLeague.Active : s.League;
                DrawTeamLogo(g,s==null?null:s.TrackedLogo,framed ? new RectangleF(162,16.5f,14,14) : new RectangleF(160,11,16,16),gray,true,
                    league.TeamLabel(league.TrackedCode, null),badges);
                g.DrawString(s==null?"赛程加载中":s.Pending?"等待更新":"更新失败",label,muted,TextRow(framed,framed?14:11,20),center);
                return;
            }

            if(s.Today!=null)
            {
                bool important=s.Active;
                Pair(g,s.TrackedLogo,s.TodayOpponentLogo,framed?(important?27:23.5f):(important?23:19),
                    framed?(important?26:14):(important?34:16),important?blue:gray,!important,label,center,important?bright:muted,framed,s.Today,badges);
                LeagueGame match=s.Today;
                if(!important)PaintOutcome(g,match,dark,alpha,framed);
                bool scored=match.State=="in" || match.State=="post";
                string detail=scored ? (match.HasFinalScore ? match.TrackedScore : "—") :
                    (match.TimeValid?match.Beijing.ToString("HH:mm"):"时间待定");
                g.DrawString(detail,!scored&&!match.TimeValid?label:important?importantNumber:smallNumber,important?bright:muted,
                    framed ? TextRow(true,important?12:14,important?18:12) : TextRow(false,important?5:9,important?23:16),center);
                if(match.State=="in")
                {
                    g.DrawString(GameClock(match),label,bright,TextRow(framed,29,framed?12:14),center);
                }
                else if(match.State=="pre")g.DrawString("北京时间",label,bright,TextRow(framed,29,framed?12:14),center);
                else if(match.State=="post")
                    g.DrawString(match.Beijing.ToString("M/d"),label,muted,TextRow(framed,framed?26:25,framed?12:13),center);
                PaintNext(g,s,label,date,importantNumber,smallNumber,center,blue,gray,bright,muted,!important,framed,badges);
            }
            else
            {
                bool rec=s.Recommended!=null;
                DrawTeamLogo(g,s.TrackedLogo,framed ? new RectangleF(162,16.5f,14,14) : new RectangleF(160,11,16,16),gray,true,s.League.TeamLabel(s.League.TrackedCode,null),badges);
                if(rec)DrawTeamLogo(g,s.RecommendedLogo,framed ? new RectangleF(209,13.8f,22,22) : new RectangleF(207,5,30,30),blue,false,
                    s.Recommended.TeamLabel(s.RecommendedTeam),badges);
                g.DrawString(rec?"无赛 · 推荐":"今日无赛",label,muted,TextRow(framed,framed?14:10,19),center);
                PaintNext(g,s,label,date,importantNumber,smallNumber,center,blue,gray,bright,muted,true,framed,badges);
            }
        }
    }
    private static void PaintOutcome(Graphics g,LeagueGame match,bool dark,int alpha,bool framed)
    {
        MatchOutcome outcome=match.TrackedOutcome;
        if(outcome==MatchOutcome.Unknown)return;
        GraphicsState state=g.Save();
        try
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            // Upper-right of the tracked club crest, leaving the matchup separator clear.
            float x=framed?175:176, y=framed?16.5f:11, radius=framed?3.7f:4.7f;
            Color color=outcome==MatchOutcome.Win?Color.FromArgb(24,164,111):
                outcome==MatchOutcome.Draw?Color.FromArgb(178,126,49):Color.FromArgb(225,71,91);
            using(SolidBrush fill=new SolidBrush(Color.FromArgb(alpha,color)))
            using(Pen border=new Pen(Color.FromArgb(alpha,dark?Color.FromArgb(22,29,38):Color.FromArgb(246,250,252)),framed?.8f:1.1f))
            using(Pen glyph=new Pen(Color.FromArgb(alpha,Color.White),framed?.9f:1.35f))
            {
                g.FillEllipse(fill,x-radius,y-radius,radius*2,radius*2);
                g.DrawEllipse(border,x-radius,y-radius,radius*2,radius*2);
                glyph.StartCap=glyph.EndCap=LineCap.Round;
                glyph.LineJoin=LineJoin.Round;
                if(outcome==MatchOutcome.Win)
                    g.DrawLines(glyph,new PointF[]{new PointF(x-2.2f,y),new PointF(x-.6f,y+1.6f),new PointF(x+2.3f,y-1.7f)});
                else if(outcome==MatchOutcome.Draw)g.DrawLine(glyph,x-1.7f,y,x+1.7f,y);
                else
                {
                    g.DrawLine(glyph,x-1.7f,y-1.7f,x+1.7f,y+1.7f);
                    g.DrawLine(glyph,x-1.7f,y+1.7f,x+1.7f,y-1.7f);
                }
            }
        }
        finally {g.Restore(state);}
    }

    private static void Pair(Graphics g,byte[] first,byte[] second,float centerY,float size,Color color,bool gray,Font font,StringFormat center,Brush ink,bool framed,
        LeagueGame game,List<WidgetTarget> badges)
    {
        // Keep icon columns aligned; the important row gains width through larger icons.
        DrawTeamLogo(g,first,new RectangleF((framed?169:168)-size/2,centerY-size/2,size,size),color,gray,game.TeamLabel(game.League.TrackedCode),badges);
        DrawTeamLogo(g,second,new RectangleF((framed?220:222)-size/2,centerY-size/2,size,size),color,gray,game.TeamLabel(game.Opponent),badges);
        g.DrawString("×",font,ink,new RectangleF(189,centerY-7,12,14),center);
    }
    private static void PaintNext(Graphics g,LeagueSnapshot s,Font label,Font date,Font importantNumber,Font smallNumber,StringFormat center,Color blue,Color gray,Brush bright,Brush muted,bool important,bool framed,List<WidgetTarget> badges)
    {
        if(s.Next==null)
        {
            g.DrawString("暂无下场赛程",label,muted,TextRow(framed,framed?45:49,framed?18:20),center);
            return;
        }
        Pair(g,s.TrackedLogo,s.NextOpponentLogo,framed?53:(important?58:61),
            framed?(important?26:14):(important?34:16),important?blue:gray,!important,label,center,important?bright:muted,framed,s.Next,badges);
        string day=s.Next.TimeValid?s.Next.Beijing.ToString("M/d")+" 下场":"下场";
        g.DrawString(day,important?date:label,important?bright:muted,
            framed ? TextRow(true,important?37:41,important?14:12) : TextRow(false,important?39:47,important?14:12),center);
        RectangleF timeBounds=framed ? TextRow(true,51,16) : TextRow(false,important?53:59,important?23:16);
        if(!s.Next.TimeValid)g.DrawString("时间待定",label,important?bright:muted,timeBounds,center);
        else if(framed)PaintFramedTime(g,s.Next.Beijing.ToString("HH:mm"),important?importantNumber:smallNumber,label,important?bright:muted,timeBounds,center);
        else TimeLine(g,s.Next.Beijing.ToString("HH:mm"),important?importantNumber:smallNumber,label,important?bright:muted,timeBounds);
    }

    private static void PaintFramedTime(Graphics g,string time,Font number,Font label,Brush ink,RectangleF bounds,StringFormat center)
    {
        using (var digits = new GraphicsPath())
        using (var zone = new GraphicsPath())
        using (var format = new StringFormat(StringFormat.GenericTypographic))
        {
            digits.AddString(time, number.FontFamily, (int)number.Style, number.Size, PointF.Empty, format);
            zone.AddString("北京", label.FontFamily, (int)label.Style, label.Size, PointF.Empty, format);
            var digitInk = digits.GetBounds();
            var zoneInk = zone.GetBounds();
            const float gap = 3;
            float width = digitInk.Width + gap + zoneInk.Width;
            float height = Math.Max(digitInk.Height, zoneInk.Height);
            if (width > bounds.Width || height > bounds.Height || zoneInk.IsEmpty)
            {
                g.DrawString(time, number, ink, bounds, center);
                return;
            }
            float left = bounds.X + (bounds.Width - width) / 2;
            float bottom = bounds.Y + (bounds.Height + height) / 2;
            using (var translate = new Matrix())
            {
                translate.Translate(left - digitInk.X, bottom - digitInk.Bottom);
                digits.Transform(translate);
                translate.Reset();
                translate.Translate(left + digitInk.Width + gap - zoneInk.X, bottom - zoneInk.Bottom);
                zone.Transform(translate);
            }
            g.FillPath(ink, digits);
            g.FillPath(ink, zone);
        }
    }

    private static void TimeLine(Graphics g,string time,Font number,Font label,Brush ink,RectangleF bounds)
    {
        using(StringFormat format=new StringFormat(StringFormat.GenericTypographic))
        {
            format.FormatFlags|=StringFormatFlags.NoWrap;
            float digits=g.MeasureString(time,number,PointF.Empty,format).Width;
            float zone=g.MeasureString("北京",label,PointF.Empty,format).Width;
            float x=bounds.X+(bounds.Width-digits-zone-3)/2;
            g.DrawString(time,number,ink,x,bounds.Y+2,format);
            float baseline=number.Size*number.FontFamily.GetCellAscent(number.Style)/number.FontFamily.GetEmHeight(number.Style);
            float smallBaseline=label.Size*label.FontFamily.GetCellAscent(label.Style)/label.FontFamily.GetEmHeight(label.Style);
            g.DrawString("北京",label,ink,x+digits+3,bounds.Y+2+baseline-smallBaseline,format);
        }
    }

    private static void DrawTeamLogo(Graphics g,byte[] bytes,RectangleF r,Color color,bool gray,string name,List<WidgetTarget> badges)
    {
        DrawLogo(g,bytes,r,color,gray);
        if (badges == null || String.IsNullOrWhiteSpace(name)) return;
        r.Inflate(1.6f,1.6f);
        badges.Add(new WidgetTarget { Bounds = r, Hint = name, ShowTooltip = true });
    }

    internal static void DrawLogo(Graphics g,byte[] bytes,RectangleF r,Color color,bool gray)
    {
        using(Pen p=new Pen(color,1.2f))g.DrawEllipse(p,r.X-1,r.Y-1,r.Width+2,r.Height+2);
        if(bytes!=null)
        {
            try
            {
                using(MemoryStream ms=new MemoryStream(bytes))
                using(Image im=Image.FromStream(ms))
                using(ImageAttributes attr=new ImageAttributes())
                {
                    ColorMatrix matrix=gray?new ColorMatrix(new float[][] { new float[]{.3f,.3f,.3f,0,0},new float[]{.59f,.59f,.59f,0,0},new float[]{.11f,.11f,.11f,0,0},new float[]{0,0,0,color.A/255f,0},new float[]{0,0,0,0,1} }):new ColorMatrix();
                    matrix.Matrix33=color.A/255f; attr.SetColorMatrix(matrix);
                    g.DrawImage(im,Rectangle.Round(r),0,0,im.Width,im.Height,GraphicsUnit.Pixel,attr);
                }
                return;
            }
            catch(ArgumentException) { }
        }
        using(Font f=Typography.Number(9))
        using(SolidBrush b=new SolidBrush(color))
        using(StringFormat sf=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center }){ using(Pen ball=new Pen(color,1.3f)) { g.DrawEllipse(ball,r.X+3,r.Y+3,r.Width-6,r.Height-6); g.DrawLine(ball,r.X+r.Width/2,r.Y+3,r.X+r.Width/2,r.Bottom-3); g.DrawLine(ball,r.X+3,r.Y+r.Height/2,r.Right-3,r.Y+r.Height/2); } }
    }
}
