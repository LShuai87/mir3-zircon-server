using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using BotContracts;
using BotService;

namespace T20_3_Replay
{
    sealed class CommandInput { public long FirstMs, LastMs; public Request Request; public CommandResult Terminal; }
    sealed class ReplayInput { public GameplayPlan Plan; public CommandInput[] Rejections; }
    static class Program
    {
        static readonly DateTime Origin=new DateTime(2026,11,17,0,0,0,DateTimeKind.Utc);
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer{MaxJsonLength=16000000,RecursionLimit=64};
        static readonly List<string> Passed=new List<string>(),Failed=new List<string>();
        static readonly List<object> Events=new List<object>();
        static GameplayPlan Plan;
        static DateTime At(long ms) { return Origin.AddMilliseconds(ms); }
        static void Check(bool ok,string name) { (ok?Passed:Failed).Add(name); }
        static uint Target(Request r) { return r==null?0:Protocol.Json().Deserialize<GameplayIntent>(r.Payload).TargetId; }
        static Observation Observe(string kind="Monster",int x=18,int y=18)
        {
            return new Observation{CharacterId=18,MapId=1,X=12,Y=12,HP=100,Gameplay=new GameplaySnapshot{
                MaxHP=100,FreeSlots=40,Gold=10000,Candidates=new[]{new CandidateView{ObjectId=70,Kind=kind,X=x,Y=y}}}};
        }
        static GameplayBrain Seed(Observation o,out Request request)
        {
            var b=new GameplayBrain(Plan){State="Hunt"};request=b.Decide(o,At(0));
            request.Operation="Command";request.CharacterId=18;request.CommandSeq=1;request.CommandId="bounded-18:1";
            b.Pending=request;return b;
        }
        static Response Receipt(Request request,string state,string code=Codes.Ok)
        { return new Response{Code=Codes.Ok,Results=new[]{new CommandResult{CommandId=request.CommandId,CommandSeq=request.CommandSeq,State=state,Code=code}}}; }
        static Request Envelope(Request r) { r.Operation="Command";r.CharacterId=18;r.CommandSeq=1;r.CommandId="yielded-18:1";return r; }
        static string EnvelopeJson(Request r) {return Json.Serialize(new SortedDictionary<string,object>(typeof(Request).GetProperties().ToDictionary(p=>p.Name,p=>p.GetValue(r,null)),StringComparer.Ordinal));}
        static int Errors(GameplayBrain b) {return (int)typeof(GameplayBrain).GetField("errors",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(b);}
        static void MovingClaim()
        {
            Request request;var o=Observe();var b=Seed(o,out request);var original=EnvelopeJson(request);
            Check(request.Action=="MoveTo","far target begins ordinary MoveTo");
            Check(b.ClaimedTarget(At(2999))==70,"recent pending movement remains claimed");
            Check(b.ClaimedTarget(At(3000))==0,"pending movement expires exactly at 3000ms");
            b.Complete(new CommandResult{State="Accepted",Code=Codes.Ok},At(4000));
            b.Complete(new CommandResult{State="Running",Code=Codes.Ok},At(20000));
            Check(b.ClaimedTarget(At(20000))==0,"Accepted and Running do not renew movement ownership");
            Check(ReferenceEquals(b.Pending,request) && EnvelopeJson(b.Pending)==original && b.Decide(o,At(20000))==null,"claim expiry preserves unique Pending identity and payload");
            var sends=new List<string>();
            GameplayDispatch.Visit(b,new Request{Operation="Observe"},r=>{sends.Add(r.Operation);Check(EnvelopeJson(r)==original,"long move polls original envelope");return Receipt(r,"Running");},Envelope,()=>new HashSet<uint>(),()=>At(20000));
            Check(sends.SequenceEqual(new[]{"Command"}),"Running long move performs no fresh Observe or replacement command");
            var near=Observe("Monster",13,12);var peer=new GameplayBrain(Plan){State="Hunt"};
            var next=peer.Decide(near,At(20000),new HashSet<uint>(new[]{b.ClaimedTarget(At(20000))}));
            Check(next?.Action=="Attack" && Target(next)==70,"nearby peer can attack after moving advisory claim expires");
            b.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},At(21000));
            Check(b.Pending==null && b.ClaimedTarget(At(23999))==70 && b.ClaimedTarget(At(24000))==0,"long move success retains only bounded arrival window");
            o.X=17;o.Y=18;o.Gameplay.CandidatesTruncated=true;o.Gameplay.Candidates=new CandidateView[0];
            Check(b.Decide(o,At(22000))==null && b.ClaimedTarget(At(22000))==0,"arrival with absent nearby target never blindly attacks");
            Events.Add(new{scenario="movement",deadlineMs=3000,pendingAfterExpiry=original,peerSelected=next,arrivalMissingTarget=b.WaitReason});
        }
        static void Interaction(string kind,string action)
        {
            Request request;var o=Observe(kind,13,12);var b=Seed(o,out request);
            Check(request.Action==action && b.ClaimedTarget(At(20000))==70,action+" keeps unresolved interaction owned beyond movement TTL");
            b.Complete(new CommandResult{State="Running",Code=Codes.Ok},At(20000));
            Check(ReferenceEquals(request,b.Pending) && b.ClaimedTarget(At(20000))==70,action+" Running retains original Pending and claim");
            var peer=new GameplayBrain(Plan){State="Hunt"};
            Check(peer.Decide(o,At(20000),new HashSet<uint>{b.ClaimedTarget(At(20000))})==null,action+" normal single-target ownership prevents peer duplication");
            b.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},At(21000));
            Check(b.Pending==null && b.ClaimedTarget(At(21000))==0,action+" success releases claim");
            b=Seed(o,out request);b.Complete(new CommandResult{State="Rejected",Code="Blocked"},At(21000));
            Check(b.Pending==null && b.ClaimedTarget(At(21000))==0,action+" rejection releases claim");
            b=Seed(o,out request);b.HaltReason="operator";
            Check(b.ClaimedTarget(At(20000))==0,action+" halt releases claim");
        }
        static void YieldedPending(string kind,int x,string action,string mode)
        {
            long elapsed=0;bool maintenance=false;int observed=0,envelopes=0,sent=0;
            var budget=new GameplayBudget(()=>elapsed,()=>maintenance);
            if(mode=="requests") { bool filled=true;for(int i=0;i<31;i++) filled &= budget.Take();Check(filled,action+" prefill 31 request slots"); }
            var b=new GameplayBrain(Plan){State="Hunt"};var o=Observe(kind,x,12);
            GameplayDispatch.Visit(b,new Request{Operation="Observe"},r=>{
                if(!budget.Take()) return null;
                if(r.Operation=="Observe") { observed++;if(mode=="elapsed")elapsed=200;if(mode=="maintenance")maintenance=true;return new Response{Code=Codes.Ok,Observations=new[]{o}}; }
                sent++;return Receipt(r,"Running");
            },r=>{envelopes++;return Envelope(r);},()=>new HashSet<uint>(),()=>At(0));
            var pending=b.Pending;var payload=EnvelopeJson(pending);
            Check(pending?.Action==action && observed==1 && sent==0 && envelopes==1,action+" "+mode+" yields one unsent Pending");
            Check(b.ClaimedTarget(At(20000))==(action=="MoveTo"?0u:70u),action+" "+mode+" unsent claim follows action lifetime");
            elapsed=0;maintenance=false;budget=new GameplayBudget(()=>elapsed,()=>maintenance);
            GameplayDispatch.Visit(b,new Request{Operation="Observe"},r=>{
                Check(budget.Take(),action+" "+mode+" resumed send within budget");
                Check(ReferenceEquals(r,pending) && EnvelopeJson(r)==payload,action+" "+mode+" resumes exact envelope and payload");
                sent++;return Receipt(r,"Running");
            },r=>{envelopes++;return Envelope(r);},()=>new HashSet<uint>(),()=>At(20000));
            Check(ReferenceEquals(b.Pending,pending) && observed==1 && sent==1 && envelopes==1,action+" "+mode+" resume does not observe or allocate another envelope");
            Events.Add(new{scenario="budget-yield",action,mode,claimedAt20s=b.ClaimedTarget(At(20000)),pending=payload,observed,envelopes,sent});
        }
        static void RecordedRejections(CommandInput[] commands)
        {
            var b=new GameplayBrain(Plan){State="Hunt"};int polls=0,observes=0;long ms=0;
            Func<Request,Response> send=r=>{if(r.Operation=="Observe"){observes++;return new Response{Code=Codes.Ok,Observations=new[]{Observe()}};}polls++;return Receipt(r,"Rejected","Blocked");};
            for(int i=0;i<commands.Length;i++)
            {
                var c=commands[i];b.Pending=c.Request;ms=c.LastMs;
                Check(c.Terminal.State=="Rejected" && c.Terminal.Code=="Blocked","role20 recorded terminal Blocked "+i);
                GameplayDispatch.Visit(b,new Request{Operation="Observe"},send,Envelope,()=>new HashSet<uint>(),()=>At(ms));
                Check(b.Pending==null && Errors(b)==i+1,"role20 consumes rejection and clears Pending "+i);
                Check((b.HaltReason!=null)==(i==2),"role20 stops only on third rejection "+i);
                Events.Add(new{scenario="role20",atMs=ms,request=c.Request,terminal=c.Terminal,errors=Errors(b),b.HaltReason});
            }
            Check(polls==3 && observes==2,"third role20 rejection halts before further Observe");
            GameplayDispatch.Visit(b,new Request{Operation="Observe"},send,Envelope,()=>new HashSet<uint>(),()=>At(ms+10000));
            Check(polls==3 && observes==2,"halted role20 performs no more IO");
            b=new GameplayBrain(Plan){State="Hunt"};b.Pending=commands[0].Request;
            b.Complete(commands[0].Terminal,At(commands[0].LastMs));
            b.Pending=commands[1].Request;b.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},At(commands[1].LastMs));
            b.Pending=commands[2].Request;b.Complete(commands[2].Terminal,At(commands[2].LastMs));
            Check(Errors(b)==1 && b.HaltReason==null,"successful command resets consecutive rejection count");
        }
        public static int Main(string[] args)
        {
            try
            {
                var input=Json.Deserialize<ReplayInput>(File.ReadAllText(args[0]));
                Plan=new GameplayPlan{TownMapId=1,TownX=4,TownY=4,HuntMapId=1,HuntX=12,HuntY=12,StartHourUtc=0,EndHourUtc=24};
                MovingClaim();Interaction("Monster","Attack");Interaction("Item","Loot");
                foreach(var mode in new[]{"requests","elapsed","maintenance"})
                {YieldedPending("Monster",18,"MoveTo",mode);YieldedPending("Monster",13,"Attack",mode);YieldedPending("Item",13,"Loot",mode);}
                RecordedRejections(input.Rejections);
                File.WriteAllText(args[1],Json.Serialize(new{task="T20.3",clock="synthetic UTC origin plus milliseconds",syntheticSafetyPlan=Plan,passed=Passed.ToArray(),failed=Failed.ToArray(),events=Events.ToArray()}));
                Console.WriteLine("T20.3 safety checks passed: "+Passed.Count+"; failed: "+Failed.Count);
                foreach(var failure in Failed) Console.WriteLine("FAILED: "+failure);
                return Failed.Count==0?0:2;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
