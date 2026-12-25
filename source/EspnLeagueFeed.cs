using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

internal static class EspnLeagueFeed
{
    private static Dictionary<string,object> Obj(object o) { return o as Dictionary<string,object> ?? new Dictionary<string,object>(); }
    private static object Get(Dictionary<string,object> o,string k) { object v; return o.TryGetValue(k,out v) ? v : null; }
    private static string Str(object o) { return Convert.ToString(o,CultureInfo.InvariantCulture); }
    private static IEnumerable<object> Arr(object o) { return o as object[] ?? new object[0]; }

    internal static SportsTeam[] ParseTeams(string json,bool football)
    {
        var root=Obj(new JavaScriptSerializer {MaxJsonLength=8388608}.DeserializeObject(json));
        var teams=new List<SportsTeam>();
        foreach(var sport in Arr(Get(root,"sports")))
        foreach(var league in Arr(Get(Obj(sport),"leagues")))
        foreach(var member in Arr(Get(Obj(league),"teams")))
        {
            var row=Obj(Get(Obj(member),"team"));
            int id;
            if(!Int32.TryParse(Str(Get(row,"id")),out id)||id<=0)continue;
            string code=Str(Get(row,"abbreviation")).ToUpperInvariant();
            if(!football)code=NbaTeamNames.Normalize(code);
            string english=Str(Get(row,"displayName"));
            string name=football?PremierLeagueReader.TeamLabel(code,english):NbaTeamNames.Label(code,english);
            teams.Add(new SportsTeam {Id=id,Code=code,Name=name,English=english});
        }
        return teams.ToArray();
    }

    internal static List<LeagueGame> Parse(string json, SportsLeague league)
    {
        JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength=8388608 };
        Dictionary<string,object> root = Obj(serializer.DeserializeObject(json));
        object events;
        if (!root.TryGetValue("events", out events) || !(events is object[])) throw new InvalidDataException("Invalid events");
        List<LeagueGame> result = new List<LeagueGame>();
        foreach (object item in (object[])events)
        {
            Dictionary<string,object> e = Obj(item), c = null;
            foreach (object competition in Arr(Get(e,"competitions"))) { c=Obj(competition); break; }
            if (c == null) continue;
            LeagueGame game = new LeagueGame { League = league };
            game.Id=Str(Get(e,"id"));
            if (!DateTimeOffset.TryParse(Str(Get(e,"date")),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out game.Start)) continue;
            game.TimeValid = Get(c,"timeValid") == null || !Get(c,"timeValid").Equals(false);
            foreach (object competitor in Arr(Get(c,"competitors")))
            {
                Dictionary<string,object> t=Obj(competitor), team=Obj(Get(t,"team"));
                string abbreviation=Str(Get(team,"abbreviation")).ToUpperInvariant();
                if(!league.IsFootball)abbreviation=NbaTeamNames.Normalize(abbreviation);
                string name=Str(Get(team,"displayName"));
                object rawScore=Get(t,"score");
                string score=rawScore is Dictionary<string,object> ? Str(Get(Obj(rawScore),"displayValue")) : Str(rawScore);
                if (Str(Get(t,"homeAway"))=="home") { game.Home=abbreviation; game.HomeName=name; game.HomeScore=score; }
                else { game.Away=abbreviation; game.AwayName=name; game.AwayScore=score; }
            }
            Dictionary<string,object> status=Obj(Get(c,"status")), type=Obj(Get(status,"type"));
            game.State=Str(Get(type,"state")); game.Status=Str(Get(type,"name")); game.Clock=Str(Get(status,"displayClock"));
            int.TryParse(Str(Get(status,"period")),out game.Period);
            if (!String.IsNullOrEmpty(game.Home) && !String.IsNullOrEmpty(game.Away)) result.Add(game);
        }
        return result;
    }
    private static string RequestText(Uri address,IWebProxy proxy)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        HttpWebRequest req=(HttpWebRequest)WebRequest.Create(address);
        req.Timeout=12000; req.ReadWriteTimeout=12000; req.UserAgent="MouseBattery/1.0";
        req.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        req.Proxy=proxy;
        using(SourceReadContext.Watch(req))
        using(WebResponse response=req.GetResponse())
        using(Stream stream=response.GetResponseStream())
        using(var reader=new StreamReader(stream,Encoding.UTF8))return reader.ReadToEnd();
    }

    internal static string Download(string url)
    {
        var address=new Uri(url);
        Uri proxy; string configured=Environment.GetEnvironmentVariable("HTTPS_PROXY");
        IWebProxy route=Uri.TryCreate(configured,UriKind.Absolute,out proxy) && (proxy.Scheme=="http" || proxy.Scheme=="https") ?
            new WebProxy(proxy) : WebRequest.DefaultWebProxy;
        return Download(address,route,RequestText);
    }

    internal static string Download(Uri address,IWebProxy proxy,Func<Uri,IWebProxy,string> request)
    {
        try { return request(address,proxy); }
        catch(WebException error)
        {
            if(SourceReadContext.Stopped||proxy==null||!RetryDirect(error))throw;
            Uri gateway=proxy.GetProxy(address);
            if(gateway==null||gateway==address||!gateway.IsLoopback)throw;
            if(error.Response!=null)error.Response.Dispose();
            return request(address,null);
        }
    }

    private static bool RetryDirect(WebException error)
    {
        // A local proxy may not be ready when the widget starts on Windows login.
        switch(error.Status)
        {
            case WebExceptionStatus.ConnectFailure:
            case WebExceptionStatus.ConnectionClosed:
            case WebExceptionStatus.ProxyNameResolutionFailure:
            case WebExceptionStatus.ReceiveFailure:
            case WebExceptionStatus.SendFailure:
            case WebExceptionStatus.Timeout:
                return true;
            case WebExceptionStatus.ProtocolError:
                var response=error.Response as HttpWebResponse;
                return response!=null&&(response.StatusCode==HttpStatusCode.BadGateway||response.StatusCode==HttpStatusCode.GatewayTimeout);
            default:
                return false;
        }
    }

    internal static void Record(LeagueSnapshot current, string error, DateTime now, IncidentHistory incidents,
        IncidentKind kind, string file)
    {
        if (incidents != null) incidents.Observe(kind, error != null, now);
        try
        {
            string report = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + "\r\n" + current.Summary() +
                "\r\n来源：ESPN\r\n" + (current.Error ?? "读取正常") +
                "\r\n上次成功获取：" + DataStatusText.Time(current.Updated);
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file), report, Encoding.UTF8);
        }
        catch { }
    }
}
