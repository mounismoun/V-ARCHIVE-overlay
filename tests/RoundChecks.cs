using VTrack.Recognition;
using VTrack.Storage;

namespace VTrack.Tests;
internal static partial class Program
{
    static void RoundChecks()
    {
        var board = new Layout(Screen.Round, new(400,140,228,407), 1);
        var summary = new Layout(Screen.MatchResult, new(0,0,1920,1080), 0);
        Play P(int i) => new() { Title = i, Profile = 7, Round = i, Side = 1, Button = 6, Pattern = "SC",
            Judge = "HD", Rate = 9900, Mc = false, Breaks = 1, Left = new("me",9900,1), Right = new("other",9800,2) };
        Play Row(int i) => new() { Title = i, Profile = 7, Round = i, Ended = true, Button = 6, Pattern = "SC",
            Left = new("",null,null,Raw:990000), Right = new("",null,null,Raw:980000) };
        var t = new Tracker();
        for (int i = 1; i <= 3; i++)
        {
            t.Observe(board, P(i), i * 1000);
            t.Observe(board, P(i), i * 1000 + 250);
        }
        Play[] rows = [Row(1), Row(2), Row(3)];
        var paired = new List<Play>();
        for (int j = 0; j < 6; j++)
        {
            bool read = !t.Settled || summary.Kind != t.LastScreen;
            paired.AddRange(t.ObserveSummary(summary, !read ? [] : j < 2 ? rows[..2] : rows, 4000+j*200,false));
        }
        Check(paired.Select(p => p.Round).SequenceEqual(new int?[] { 1,2,3 }), "R3 appears after R1/R2, each confirmed once");
        var mixed = Tracker.MergeRound(P(3), P(3) with { Left = new("me",null,2), Rate = null, Breaks = 2 });
        Check(mixed.Rate != 9900 || mixed.Breaks != 2, "must never mix RATE and BREAK across frames");
        Check(Analyzer.SelectSide(new() { GameNick = "me", Side = 2 }, "a","b") == 0, "side override cannot replace name proof");
    }
    static void BattleChecks(Catalog db)
    {
        var b = new Layout(Screen.Round,new(400,120,228,407),2);
        var s = new Layout(Screen.MatchResult,new(0,0,1920,1080),0);
        var off = new Layout(Screen.Other,default,0);
        var cfg = new Preferences { UserNo = 7, Nick="archive",GameNick="me" };
        Play Panel(int round, int side=1) => new()
        {
            Profile=7, Title=0, Name=db.Get(0)!.Name, Round=round, Button=6,Pattern="NM",Judge="HD",
            Side=side,IdentitySeen=true,Player="me", ChartSeen=true,Gear=2,
            Left=new(side==1?"me":"they",9326,1),Right=new(side==2?"me":"they",9165,3),
            Lead=16051,Leader=1, Rate=side==1?9326:9165,Breaks=side==1?1:3, Mc=false
        };
        Play Score(int round) => new() { Profile=7,Title=0,Round=round,Button=6,Pattern="NM",Ended=true,ChartSeen=true,
            Left=new("",null,null,Raw:932615), Right=new("",null,null,Raw:916564) };
        Tracker Mode(string tag)
        {
            var t = new Tracker();
            t.Context(tag,10); t.Context(tag,300); return t;
        }
        foreach (var mode in new[] { "ladder","vs" })
        {
            var lost = Mode(mode);
            lost.Observe(b,Panel(1),500);
            lost.Observe(b,Panel(1),800);
            lost.Observe(off,null,900);
            var selection = off with { Kind=Screen.Select };
            Check(lost.Observe(selection,null,1600).Count==0 && lost.Observe(selection,null,2300).Count==0 &&
                lost.InMatch && lost.Flush()==null,"brief false selection cannot discard or save a live panel");
            lost.ObserveSummary(s,[Score(1)],3000);
            Check(lost.ObserveSummary(s,[Score(1)],3500).Single().CanAuto(cfg),"summary after a false selection");
            var quit = Mode(mode);
            quit.Observe(b,Panel(1),500);
            quit.Context("menu",1000);
            Check(quit.Context("menu",1600).Count==0 && !quit.InMatch && quit.Flush()==null,
                "leaving a match without any finish evidence");
            var capture = Mode(mode);
            capture.Observe(b,Panel(1),500);
            capture.Observe(b,Panel(1),800);
            Check(capture.ObserveSummary(s,[Score(1)],1000).Count==0,"one table cannot confirm a match");
            capture.ResetVotes(resumeCapture:true);
            var changed = Score(1) with { Left=new("",null,null,Raw:932616) };
            Check(capture.ObserveSummary(s,[changed],11000).Count==0 &&
                capture.ObserveSummary(s,[Score(1)],11300).Count==0,"refocus cannot combine different scores");
            capture.ResetVotes(resumeCapture:true);
            Check(capture.ObserveSummary(s,[Score(1)],12500).Single().CanAuto(cfg) &&
                capture.ObserveSummary(s,[Score(1)],12800).Count==0,"same match confirmed once after refocus");

            var nextMatch = Mode(mode);
            nextMatch.Observe(b,Panel(1),500);
            nextMatch.Observe(b,Panel(1),800);
            nextMatch.ObserveSummary(s,[Score(1)],1000);
            nextMatch.ResetVotes(resumeCapture:true);
            nextMatch.Context("menu",5000);
            Check(nextMatch.Context("menu",5500).Single() is { Trusted:false, Provisional:true } &&
                nextMatch.ObserveSummary(s,[Score(1)],6000).Count==0 && !nextMatch.InMatch,
                "a return to the menu ends the old attempt");
        }
        foreach (var mode in new[] { "ladder","vs" })
        foreach (int count in new[] { 2,3,4 })
        foreach (int side in new[] { 1,2 })
        foreach (int gear in new[] { 1,2,3 })
        {
            var t = Mode(mode); var folder = Scratch();
            try
            {
                using var store = new Store(folder);
                store.Settings = cfg;
                var saved = new List<Play>();
                void Collect(List<Play> plays)
                {
                    foreach (var play in plays)
                    {
                        var row = store.Save(play,db,!play.Trusted,true);
                        if (play.Trusted && row != null)
                        {
                            Check(row.Status == States.Pending && play.CanAuto(cfg),"one automatic request per complete round");
                            saved.Add(play);
                        }
                    }
                }
                for (int i=1;i<=Math.Min(count,3);i++)
                {
                    var p = Panel(i,side) with { Gear=gear };
                    if (count==4 && i==3) p = p with { Lead=0,Leader=0,Right=p.Right! with { Rate=9326 },Rate=9326 };
                    for (int j=0;j<5;j++) Collect(t.Observe(b with {Gear=gear},p,i*3000+j*230));
                    if (i==1)
                    {
                        Collect(t.ObserveSummary(s,[Score(i)],4100));
                        Collect(t.ObserveSummary(s,[Score(i)],4400));
                        Check(saved.Count==1,"intermediate score without full RESULT");
                    }
                }
                if (count==4)
                {
                    t.Observe(off,null,10500);
                    t.Context("rematch",10800); t.Context("rematch",11100);
                    var next = Panel(3,side) with { Judge="MX",Gear=gear };
                    var reset = next with { Left=next.Left! with { Rate=0,Breaks=0 },Right=next.Right! with { Rate=0,Breaks=0 },Rate=0,Breaks=0,Lead=0,Leader=0 };
                    Collect(t.Observe(b,reset,11500)); Collect(t.Observe(b,reset,11900));
                    Collect(t.Observe(b,next,12500)); Collect(t.Observe(b,next,12800));
                }
                Play[] rows = count == 2 ? [Score(1),Score(2)] : [Score(1),Score(2),Score(3)];
                for (int k=0;k<7;k++) Collect(t.ObserveSummary(s,k<2 ? rows[..2] : rows,14000+k*250));
                Check(store.Counts(7)==(count,0,count) && saved.Count==count && saved.DistinctBy(p=>p.Id).Count()==count,
                    $"{mode} {count} games, side {side} gear {gear}, no duplicate or lost row");
                Check(saved.All(p => p.MatchId==saved[0].MatchId && p.MatchMode==mode && p.Mc==false &&
                    p.Breaks==(side==1?1:3)) && saved[^1].Rate==(side==1?9326:9165),"side independent of gear");
                if (count==4) Check(saved.Any(p => p is { Round:3, Attempt:2,Judge:"MX" }) &&
                    saved.Any(p => p is { Round:3,Attempt:1,Judge:"HD",Raw:null }),"independent tied final attempt");
            }
            finally { Clean(folder); }
        }

        var plain = Panel(1);
        Play Pair(IEnumerable<Play> panels,Play? result=null,string mode="ladder")
        {
            var t = Mode(mode);
            int m = 1000;
            foreach (var p in panels) { t.Observe(b,p,m); m+=250; }
            var row = result ?? Score(1);
            t.ObserveSummary(s,[row],m);
            return t.ObserveSummary(s,[row],m+300).Single();
        }
        var kanji = plain with { Title=781,Name="脳天直撃",Jacket=new(781,"脳天直撃",true,false) };
        var kanjiRow = Score(1) with { Title=781,Name=kanji.Name,ChartSeen=false,Jacket=new(781,kanji.Name,false,false) };
        Check(Pair([kanji,kanji],kanjiRow).Trusted &&
            !Pair([kanji,kanji],kanjiRow with { Jacket=null }).Trusted &&
            !Pair([kanji,kanji],kanjiRow with { Left=new("",null,null,Raw:932690) }).Trusted,
            "kanji summary requires independent panel, jacket and score agreement");
        var unknown = plain with { Round=null };
        foreach (string mode in new[]{"vs","ladder"})
        {
            var t = Mode(mode);
            t.Observe(b,unknown,700); t.Observe(b,unknown,950);
            Check(t.Current?.Round==null && t.NeedSummary && t.WantRow(2),"retain unnumbered board");
            Check(t.ObserveSummary(s,[Score(2)],1200).Count==0,"one row is not proof");
            var resolved=t.ObserveSummary(s,[Score(2)],1500).Single();
            Check(resolved.Round==2 && resolved.CanAuto(cfg) && !t.NeedSummary &&
                t.ObserveSummary(s,[Score(2)],1800).Count==0,"bind once to a unique score row");

            t = Mode(mode);
            t.Observe(b,unknown,700); t.Observe(b,unknown,950);
            var id=t.Current!.Id;
            t.Observe(b,plain,1200); t.Observe(b,plain,1500);
            Check(t.Current is {Round:1} && t.Current.Id==id,"late header keeps the same attempt");
            t.Observe(b,unknown,1800);
            Check(t.Current is {Round:1} && t.Current.Id==id,"missing header keeps known round");

            t=Mode(mode);
            t.Observe(b,unknown,700); t.Observe(b,unknown,950);
            var pending=t.ObserveSummary(s,[Score(1),Score(2)],1200).Single();
            Check(!pending.Trusted && pending.Round==null &&
                t.ObserveSummary(s,[Score(1),Score(2)],1500).Count==0,"identical rounds stay in review");
            var scratch=Scratch();
            try
            {
                using var store=new Store(scratch);
                store.Settings=cfg;
                Check(store.Save(pending,db,true,false)?.Status==States.Review,"store unresolved panel");
                var different=Score(2) with {Left=new("",null,null,Raw:932617)};
                t.ObserveSummary(s,[Score(1),different],1800);
                var recovered=t.ObserveSummary(s,[Score(1),different],2100).Single();
                Check(recovered.Id==pending.Id && recovered.Round==1 && recovered.Trusted &&
                    store.Save(recovered,db,false,true)?.Status==States.Pending &&
                    store.Save(recovered,db,false,true)==null && store.Counts(7)==(1,0,1),"promote provisional slot once");
            }
            finally {Clean(scratch);}

            t=Mode(mode);
            t.Observe(b,unknown,700); t.Observe(b,unknown,950);
            var wrong=Score(1) with {Pattern="SC"};
            Check(t.ObserveSummary(s,[wrong],1200).Count==0,"partial table does not immediately show a failure");
            var rejected=Enumerable.Range(1,5).SelectMany(k=>t.ObserveSummary(s,[wrong],1200+k*200)).Single();
            Check(!rejected.Trusted && rejected.Round==null,"wrong chart cannot bind");
            t=Mode(mode);
            t.Observe(b,plain,700); t.Observe(b,plain,950);
            var early=Score(1) with {Pattern=null};
            t.ObserveSummary(s,[early],1200);
            var issue=t.ObserveSummary(s,[early],1500).Single();
            Check(issue.ChartDetail?.Contains("난이도")==true && !issue.Trusted,"specific result OCR issue");
            t.Observe(b,Panel(2),2100); t.Observe(b,Panel(2),2400);
            t.ObserveSummary(s,[Score(1),Score(2)],3000);
            var later=t.ObserveSummary(s,[Score(1),Score(2)],3300);
            Check(later.Count==2 && later.All(p=>p.Trusted) && later.Any(p=>p.Id==issue.Id && p.Late),
                "a cumulative table can resolve an older chart");
        }
        var hidden = plain with { Judge=null,CleanGap=true };
        Check(Pair(Enumerable.Repeat(hidden,5)) is { Judge:"NM",Trusted:true },"five clear readings over one second");
        Check(Pair(Enumerable.Repeat(hidden,4)) is { Judge:null,Trusted:false },"short gap not normal");
        Check(Pair([plain,plain,hidden,hidden]) is { Judge:"HD",Trusted:true },"do not erase hard with blank");
        Check(!Pair([plain,plain,plain with { Judge="MX" }]).Trusted,"conflicting judgement blocks upload");
        Check(Pair([plain,hidden,hidden,hidden,hidden,hidden]) is { Trusted:false, Judge:null } single &&
            single.Reason != RoundState.JudgeIssue,"one special badge cannot become a normal retry");
        Check(Pair([plain,plain,plain with { Judge="MX" }]).Reason != RoundState.JudgeIssue,
            "conflicting judgements cannot become a normal retry");
        Check(!Pair([plain,plain,plain with { AmbiguousSide=true }]).Trusted,"duplicate name");
        Check(!Pair([plain,plain,Panel(1,2)]).Trusted,"conflicting P1/P2");
        Check(!Pair([plain,plain],mode:"lobby").Trusted,"unconfirmed player");
        Check(!Pair([plain,plain],Score(1) with { Pattern="SC" }).Trusted,"different chart");
        Check(!Pair([plain,plain],Score(1) with { Pattern=null }).Trusted,"unknown summary difficulty");
        Check(!Pair([plain,plain],Score(1) with { Button=null }).Trusted,"unknown summary buttons");
        Check(!Pair([plain,plain],Score(1) with { Left=new("",null,null,Raw:932715),Right=new("",null,null,Raw:916664) }).Trusted,"same margin wrong rates");
        Check(!Pair([plain,plain],Score(1) with { Left=new("",null,null,Raw:932616) }).Trusted,"wrong lead");
        var reverse = plain with { Leader=2 };
        Check(!Pair([reverse,reverse]).Trusted,"wrong lead direction");
        var last = plain with { Left=new("me",null,2), Rate=null,Breaks=2 };
        Check(Pair([plain,plain,last]) is { Rate:9326,Breaks:1,Trusted:true },"never splice a partial final panel");
        var mc = plain with { Left=new("me",9326,0), Breaks=0,Mc=null };
        Check(!Pair([mc,mc]).Trusted,"zero breaks alone not MC");
        Check(Pair([mc,mc with { Mc=true,Ended=true }]) is { Trusted:true,Mc:true },"own MC evidence");
        Check(!Pair([mc,mc with { Mc=true,Ended=true,Gear=0 }]).Trusted,"unlocated gear not proof");
        var unexpectedEnd = mc with { Mc = true,Ended = true,Left = new("me",9200,0),Rate = 9200,Lead = 3500 };
        Check(!Pair([unexpectedEnd,mc,mc]).Trusted,"an early effect is not final MC");
        var changedLead = plain with { Lead = 17211 };
        Check(!Pair([plain,plain,changedLead,changedLead]).Trusted,"reject stale panel despite earlier matching numbers");
        var lane = Mode("ladder");
        lane.Observe(b, mc with { LaneReading = 3 }, 600);
        Check(lane.VerifiedLane(1) == 0,"single lane hint ignored");
        lane.Observe(b, mc with { LaneReading = 3 }, 900);
        Check(lane.VerifiedLane(1) == 3 && lane.VerifiedLane(2) == 0,"P1 can own right gear only in this round");
        lane.ResetIdentity();
        Check(lane.VerifiedLane(1) == 0, "name change clears lane proof");
        var repeat = Mode("vs");
        repeat.Observe(b,plain,700); repeat.Observe(b,plain,920);
        repeat.ObserveSummary(s,[Score(1)],1200);
        var finished = repeat.ObserveSummary(s,[Score(1)],1460).Single();
        repeat.Observe(b,plain,1700); repeat.Observe(b,plain,1980);
        Check(repeat.Current?.Id == finished.Id && repeat.Flush() == null && !repeat.WantRow(1),
            "old R1 panel briefly returns after RESULT");
        var tieGame = Mode("ladder");
        var tied = plain with { Lead = 0, Leader = 0,Right = new("they",9326,1) };
        tieGame.Observe(b,tied,600); tieGame.Observe(b,tied,900);
        Check(tieGame.CouldRematch,"tie before nickname change");
        tieGame.ResetIdentity();
        Check(!tieGame.CouldRematch,"identity change cannot inherit another player's tied result");
        var viewer = Mode("spectator");
        for (int k=0;k<20;k++) Check(viewer.Observe(b,plain,700+200*k).Count==0,"no spectator play");
        Check(viewer.ObserveSummary(s,[Score(1)],5200).Count==0 && viewer.ObserveSummary(s,[Score(1)],5500).Count==0 &&
            viewer.Flush()==null,"spectator excluded");
        var losing = Mode("ladder");
        losing.Observe(b,plain,900); losing.Observe(b,plain,1150); losing.Observe(off,null,1600);
        Check(losing.Observe(off,null,11600).Count==0 && losing.Flush()==null,"long dark gap is not completion");
        losing.Observe(b,plain,12000);
        losing.ObserveSummary(s,[Score(1)],12600);
        Check(losing.ObserveSummary(s,[Score(1)],12900).Single().Trusted,"resume tracking after interruption");
    }
}
