using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using BotContracts;
using BotService;

namespace T20_2_Replay
{
    // This executable links the production decision classes. Only input preparation,
    // transport responses, time and private-state inspection belong to this fixture.
    sealed class CommandInput
    {
        public long FirstMs, LastMs;
        public Request Request;
        public CommandResult Terminal;
        public Observation SeedObservation;
        public string FirstRef, LastRef, SeedRef;
    }
    sealed class OwnerInput
    {
        public long Role, LastRunningMs, LastPositionMs;
        public CommandInput Command;
        public Observation LastPosition;
        public string RunningRef, PositionRef;
    }
    sealed class CaseInput
    {
        public string Id, ObservationRef;
        public long AtMs;
        public Observation Observation;
        public CommandInput Prior, Expected;
        public OwnerInput[] Owners;
    }
    sealed class ReplayInput
    {
        public GameplayPlan Plan;
        public CaseInput[] Cases;
        public CommandInput[] Rejections;
    }
    static class Program
    {
        static readonly DateTime Origin = new DateTime(2026,11,17,0,0,0,DateTimeKind.Utc);
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength=16000000,RecursionLimit=64 };
        static readonly List<object> Events = new List<object>();
        static readonly List<string> Assertions = new List<string>();
        static ReplayInput Input;
        static bool RequireLocalProgress;
        static DateTime At(long ms) { return Origin.AddMilliseconds(ms); }
        static T Copy<T>(T value) { return Json.Deserialize<T>(Json.Serialize(value)); }
        static GameplayIntent Intent(Request r) { return r==null?null:Protocol.Json().Deserialize<GameplayIntent>(r.Payload); }
        static uint Target(Request r) { return Intent(r)?.TargetId??0; }
        static int Distance(Observation o,CandidateView c) { return Math.Max(Math.Abs(c.X-o.X),Math.Abs(c.Y-o.Y)); }
        static T Field<T>(GameplayBrain b,string name) { return (T)typeof(GameplayBrain).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(b); }
        static void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); Assertions.Add(message); }
        static void Event(string scenario,string phase,long atMs,object data) { Events.Add(new { scenario,phase,atMs,data }); }
        static object State(GameplayBrain b,long ms)
        {
            return new { b.State,b.HaltReason,b.WaitReason,b.Cycles,pending=Copy(b.Pending),focus=Copy(Field<CandidateView>(b,"focus")),
                focusUntilMs=Field<DateTime>(b,"focusUntil")==default(DateTime)?(double?)null:(Field<DateTime>(b,"focusUntil")-Origin).TotalMilliseconds,
                errors=Field<int>(b,"errors"),claimed=b.ClaimedTarget(At(ms)),
                avoided=Field<Dictionary<uint,DateTime>>(b,"avoided").OrderBy(x=>x.Key).Select(x=>new { target=x.Key,untilMs=(x.Value-Origin).TotalMilliseconds }).ToArray() };
        }
        static Response Receipt(Request r,string state,string code)
        { return new Response { Code=Codes.Ok,Results=new[]{new CommandResult { CommandId=r.CommandId,CommandSeq=r.CommandSeq,State=state,Code=code }} }; }
        static Request Observe(long role) { return new Request { Operation="Observe",CharacterIds=new[]{role} }; }
        static Func<Request,Request> Envelope(long role)
        {
            long seq=0;
            return r=>{ r.Operation="Command";r.CharacterId=role;r.CommandSeq=++seq;r.CommandId="replay-"+role+":"+seq;return r; };
        }
        static Observation Narrow(CommandInput c)
        {
            // The pre-command observation and payload are historical. Restricting the
            // candidates to the recorded target is an explicit reconstruction of focus.
            var o=Copy(c.SeedObservation);var i=Intent(c.Request);
            o.Gameplay.Candidates=new[]{new CandidateView { Kind="Monster",ObjectId=i.TargetId,X=i.X,Y=i.Y }};
            return o;
        }
        static GameplayBrain Seed(CommandInput c)
        {
            var b=new GameplayBrain(Input.Plan){State="Hunt"};
            Prepare(b,c);
            return b;
        }
        static void Prepare(GameplayBrain b,CommandInput c)
        {
            Check(b.Pending==null && b.HaltReason==null,"seed permits a new command "+c.FirstRef);
            var r=b.Decide(Narrow(c),At(c.FirstMs),new HashSet<uint>());
            Check(r!=null && r.Action==c.Request.Action && Target(r)==Target(c.Request),"real Decide establishes reconstructed focus "+c.FirstRef);
            Check(Json.Serialize(Intent(r))==Json.Serialize(Intent(c.Request)),"reconstructed MoveTo payload matches recorded payload "+c.FirstRef);
            b.Pending=Copy(c.Request);
        }
        static object[] CandidateAudit(Observation o,Dictionary<long,GameplayBrain> owners,long ms)
        {
            return o.Gameplay.Candidates.Select(c=>(object)new { candidate=Copy(c),distance=Distance(o,c),
                excludedReason=owners.Any(x=>x.Value.ClaimedTarget(At(ms))==c.ObjectId)?"ClaimedByPeer":null,
                claimOwners=owners.Where(x=>x.Value.ClaimedTarget(At(ms))==c.ObjectId).Select(x=>x.Key).OrderBy(x=>x).ToArray() }).ToArray();
        }
        static readonly List<object> ProgressFailures = new List<object>();
        static void CapturedClaims(CaseInput c)
        {
            var owners=c.Owners.ToDictionary(x=>x.Role,x=>Seed(x.Command));
            var claims=new HashSet<uint>(owners.Values.Select(b=>b.ClaimedTarget(At(c.AtMs))).Where(x=>x!=0));
            var subject=Seed(c.Prior);
            subject.Complete(Copy(c.Prior.Terminal),At(c.Prior.LastMs));
            Check(subject.Pending==null,"arrival consumed before fresh snapshot "+c.Id);
            Check(!c.Observation.Gameplay.Candidates.Any(x=>x.ObjectId==Target(c.Prior.Request)),"old target absent from captured arrival snapshot "+c.Id);
            var before=State(subject,c.AtMs);
            Event(c.Id,"before-decision",c.AtMs,new { observationRef=c.ObservationRef,observation=Copy(c.Observation),subject=before,
                candidates=CandidateAudit(c.Observation,owners,c.AtMs),
                owners=c.Owners.Select(x=>new { role=x.Role,state=State(owners[x.Role],c.AtMs),
                    reconstructedPendingAgeMs=c.AtMs-x.Command.FirstMs,lastRunningAgeMs=c.AtMs-x.LastRunningMs,
                    pendingFirstRef=x.Command.FirstRef,runningRef=x.RunningRef,
                    lastObservedPosition=new { x.LastPosition.X,x.LastPosition.Y,ageMs=c.AtMs-x.LastPositionMs,source=x.PositionRef },
                    distanceFromLastObservedPosition=Distance(x.LastPosition,c.Observation.Gameplay.Candidates.Single(k=>k.ObjectId==Target(x.Command.Request))) }).ToArray() });
            var next=subject.Decide(Copy(c.Observation),At(c.AtMs),claims);
            var target=c.Observation.Gameplay.Candidates.FirstOrDefault(x=>x.ObjectId==Target(next));
            var near=c.Observation.Gameplay.Candidates.Where(x=>Distance(c.Observation,x)<=1).ToArray();
            var progress=next!=null && (next.Action=="Attack" || next.Action=="Loot") && target!=null && Distance(c.Observation,target)<=1;
            if(!RequireLocalProgress)
            {
                Check(next!=null && next.Action=="MoveTo" && Target(next)==Target(c.Expected.Request),"held claims reproduce recorded remote choice "+c.Id);
                Check(Json.Serialize(Intent(next))==Json.Serialize(Intent(c.Expected.Request)),"remote choice payload matches historical command "+c.Id);
                Check(target!=null && Distance(c.Observation,target)>1,"selected target requires remote movement "+c.Id);
                Check(near.Length==4 && near.All(x=>claims.Contains(x.ObjectId)),"all four adjacent candidates excluded by held claims "+c.Id);
            }
            Event(c.Id,"after-decision",c.AtMs,new { selected=Copy(next),subject=State(subject,c.AtMs),historicalCommandRef=c.Expected.FirstRef,
                localProgressGatePassed=progress });
            if(!progress) ProgressFailures.Add(new { scenario=c.Id,expected="adjacent Attack/Loot under the reconstructed peer states",actual=next?.Action,target=Target(next),distance=target==null?(int?)null:Distance(c.Observation,target),passed=progress });

            if(RequireLocalProgress) return;
            var released=Seed(c.Prior); released.Complete(Copy(c.Prior.Terminal),At(c.Prior.LastMs));
            var releaseNext=released.Decide(Copy(c.Observation),At(c.AtMs),new HashSet<uint>());
            Check(releaseNext!=null && releaseNext.Action=="Attack" && Target(releaseNext)==near[0].ObjectId,"releasing claims restores adjacent Attack "+c.Id);
            Check(Target(releaseNext)!=Target(c.Prior.Request),"absent old target is never attacked from memory "+c.Id);
            Event(c.Id,"counterfactual-release-all",c.AtMs,new { selected=Copy(releaseNext),subject=State(released,c.AtMs),claims=new uint[0] });

            var one=near[near.Length-1];var oneClaims=new HashSet<uint>(claims);oneClaims.Remove(one.ObjectId);
            var oneSubject=Seed(c.Prior);oneSubject.Complete(Copy(c.Prior.Terminal),At(c.Prior.LastMs));
            var oneNext=oneSubject.Decide(Copy(c.Observation),At(c.AtMs),oneClaims);
            Check(oneNext!=null && oneNext.Action=="Attack" && Target(oneNext)==one.ObjectId,"releasing one adjacent claim suffices "+c.Id);
            Event(c.Id,"counterfactual-release-one",c.AtMs,new { releasedTarget=one.ObjectId,selected=Copy(oneNext),remainingClaims=oneClaims.OrderBy(x=>x).ToArray(),subject=State(oneSubject,c.AtMs) });
        }
        static void ClaimLifetime()
        {
            var source=Input.Cases[0].Owners[0].Command;var b=Seed(source);long ms=source.FirstMs+20000;
            var original=Json.Serialize(b.Pending);var held=b.ClaimedTarget(At(ms));
            Check(held==Target(source.Request),"unresolved moving owner holds claim twenty seconds after selection");
            var sent=new List<Request>();
            GameplayDispatch.Visit(b,Observe(source.Request.CharacterId),r=>{sent.Add(Copy(r));return Receipt(r,"Running",Codes.Ok);},Envelope(source.Request.CharacterId),()=>new HashSet<uint>(),()=>At(ms));
            Check(sent.Count==1 && sent[0].Operation=="Command" && Json.Serialize(b.Pending)==original,"long moving owner polls identical Pending without fresh observation");
            Event("long-moving-owner","running-after-focus-ttl",ms,new { reconstructedAgeMs=20000,subject=State(b,ms),sent=sent.ToArray(),historicalCommandRef=source.FirstRef });
            b.Complete(Receipt(b.Pending,"Succeeded",Codes.Ok).Results[0],At(ms));
            Check(b.Pending==null && b.ClaimedTarget(At(ms+2999))==held,"successful arrival gives a three second idle focus window");
            Check(b.ClaimedTarget(At(ms+3000))==0,"idle claim expires at exactly three seconds without another observation");
            Event("claim-expiry","arrival-plus-three-seconds",ms+3000,new { subject=State(b,ms+3000),claimedBeforeBoundary=b.ClaimedTarget(At(ms+2999)),claimedAtBoundary=b.ClaimedTarget(At(ms+3000)) });
            var rejected=Seed(source);rejected.Complete(Receipt(rejected.Pending,"Rejected","Blocked").Results[0],At(ms));
            Check(rejected.ClaimedTarget(At(ms))==0 && rejected.Pending==null,"rejection releases focus and claim");
            Event("claim-release","rejected-owner",ms,State(rejected,ms));
            var halted=Seed(source);halted.HaltReason="Operator stopped.";
            Check(halted.ClaimedTarget(At(ms))==0,"halted owner ceases advisory claim even before release");
            Event("claim-release","halted-owner",ms,State(halted,ms));
        }
        static void MissingTarget()
        {
            var c=Input.Cases[0];var b=Seed(c.Prior);b.Complete(Copy(c.Prior.Terminal),At(c.Prior.LastMs));
            var o=Copy(c.Observation);o.Gameplay.Candidates=new CandidateView[0];
            var next=b.Decide(o,At(c.AtMs),new HashSet<uint>());
            Check(next==null && Field<CandidateView>(b,"focus")==null,"arrival at old goal clears absent focus even in truncated snapshot");
            Event("old-target-absent","no-blind-attack",c.AtMs,new { candidateInput="captured arrival observation with candidates removed (synthetic control)",selected=Copy(next),subject=State(b,c.AtMs) });
        }
        static void BudgetYield(string mode)
        {
            var c=Input.Cases[0];var b=Seed(c.Prior);b.Complete(Copy(c.Prior.Terminal),At(c.Prior.LastMs));
            long clock=0;bool due=false;var budget=new GameplayBudget(()=>clock,()=>due);
            if(mode=="requests") for(int n=0;n<31;n++) Check(budget.Take(),"request budget prefill "+n);
            var claims=new HashSet<uint>(c.Owners.Select(x=>Target(x.Command.Request)));
            var sent=new List<Request>();var yielded=new List<Request>();int envelopes=0;var make=Envelope(18);
            Func<Request,Request> envelope=r=>{envelopes++;return make(r);};
            Func<Request,Response> send=r=>{
                if(!budget.Take()) {yielded.Add(Copy(r));return null;}
                sent.Add(Copy(r));
                if(r.Operation=="Observe") {if(mode=="elapsed") clock=200;if(mode=="maintenance") due=true;return new Response { Code=Codes.Ok,Observations=new[]{Copy(c.Observation)} };}
                return Receipt(r,"Running",Codes.Ok);
            };
            GameplayDispatch.Visit(b,Observe(18),send,envelope,()=>claims,()=>At(c.AtMs));
            var pending=b.Pending;var serialized=Json.Serialize(pending);
            Check(pending!=null && Target(pending)==85 && sent.Count==1 && yielded.Count==1 && envelopes==1,"budget "+mode+" yields after observation and retains single prepared envelope");
            Check(b.ClaimedTarget(At(c.AtMs+12000))==85,"budget "+mode+" unsent Pending retains claim past focus TTL");
            Event("budget-yield-"+mode,"prepared-but-unsent",c.AtMs,new { sent=sent.ToArray(),yielded=yielded.ToArray(),envelopes,subject=State(b,c.AtMs),claimedAfter12Seconds=b.ClaimedTarget(At(c.AtMs+12000)) });
            due=false;clock=0;budget=new GameplayBudget(()=>clock,()=>due);sent.Clear();yielded.Clear();
            GameplayDispatch.Visit(b,Observe(18),send,envelope,()=>claims,()=>At(c.AtMs+12000));
            Check(envelopes==1 && sent.Count==1 && sent[0].CommandId==pending.CommandId && ReferenceEquals(b.Pending,pending) && Json.Serialize(b.Pending)==serialized,"budget "+mode+" resumes exact identity and payload without observe or second command");
            Event("budget-yield-"+mode,"resumed-running",c.AtMs+12000,new { sent=sent.ToArray(),envelopes,subject=State(b,c.AtMs+12000) });
        }
        static void Role20()
        {
            var b=new GameplayBrain(Input.Plan){State="Hunt"};int commands=0,observations=0;var sent=new List<Request>();
            foreach(var c in Input.Rejections)
            {
                Prepare(b,c);
                var before=State(b,c.LastMs);var original=b.Pending;
                GameplayDispatch.Visit(b,Observe(20),r=>{commands++;sent.Add(Copy(r));return Receipt(r,"Running",Codes.Ok);},Envelope(20),()=>new HashSet<uint>(),()=>At(c.FirstMs));
                Check(ReferenceEquals(b.Pending,original),"role20 Running preserves Pending seq "+original.CommandSeq);
                var errorsBefore=Field<int>(b,"errors");
                GameplayDispatch.Visit(b,Observe(20),r=>{
                    sent.Add(Copy(r));
                    if(r.Operation=="Observe") {observations++;return new Response {Code=Codes.Ok,Observations=new[]{Copy(c.SeedObservation)}};}
                    commands++;return new Response { Code=Codes.Ok,Results=new[]{Copy(c.Terminal)} };
                },Envelope(20),()=>new HashSet<uint>(),()=>At(c.LastMs));
                Check(b.Pending==null && Field<int>(b,"errors")==errorsBefore+1,"role20 terminal rejection consumed exactly once seq "+original.CommandSeq);
                Check((b.HaltReason!=null)==(original.CommandSeq==6),"role20 halt threshold is third consumed rejection seq "+original.CommandSeq);
                Check(b.ClaimedTarget(At(c.LastMs))==0,"role20 rejection releases claim seq "+original.CommandSeq);
                Event("role20-three-rejections","consumed-seq-"+original.CommandSeq,c.LastMs,new { firstReceiptRef=c.FirstRef,terminalReceiptRef=c.LastRef,
                    consumedReceipt=Copy(c.Terminal),before,after=State(b,c.LastMs),stopConsoleEmittedByDispatch=false,
                    explanation="Dispatch does not log Gameplay stopped or release. Scheduler checks HaltReason on a subsequent role visit." });
            }
            Check(commands==6 && observations==2,"role20 replay polls three Running and three terminal receipts; third rejection prevents observe");
            int sends=0;
            GameplayDispatch.Visit(b,Observe(20),r=>{sends++;return null;},Envelope(20),()=>new HashSet<uint>(),()=>At(68474));
            Check(sends==0,"halted dispatch performs no I/O after third rejection");
            Event("role20-three-rejections","after-halt",68474,new { subject=State(b,68474),sends,commands,observations,
                schedulerBoundary="GameplayScheduler.TickBrains emits Gameplay stopped and calls release only when this role is next visited with budget available.",
                historicalLimit="Historical T68473 is receipt return, not proof of Complete consumption, next role visit, console timestamp or release." });

            var reset=new GameplayBrain(Input.Plan){State="Hunt"};var first=Input.Rejections[0];Prepare(reset,first);
            reset.Complete(Copy(first.Terminal),At(first.LastMs));
            var second=Input.Rejections[1];Prepare(reset,second);reset.Complete(Receipt(reset.Pending,"Succeeded",Codes.Ok).Results[0],At(second.LastMs));
            Check(Field<int>(reset,"errors")==0,"successful command resets rejection streak");
            var third=Input.Rejections[2];Prepare(reset,third);reset.Complete(Copy(third.Terminal),At(third.LastMs));
            Check(reset.HaltReason==null && Field<int>(reset,"errors")==1,"nonconsecutive third rejection does not halt");
            Event("role20-success-control","success-breaks-streak",third.LastMs,State(reset,third.LastMs));
        }
        public static int Main(string[] args)
        {
            try
            {
                if(args.Length<2 || args.Length>3 || args.Length==3 && args[2]!="--require-local-progress") throw new ArgumentException("input.json output.json [--require-local-progress]");
                RequireLocalProgress=args.Length==3;
                Input=Json.Deserialize<ReplayInput>(File.ReadAllText(args[0]));Input.Plan.Validate();
                foreach(var c in Input.Cases) CapturedClaims(c);
                if(!RequireLocalProgress) { ClaimLifetime();MissingTarget();BudgetYield("elapsed");BudgetYield("requests");BudgetYield("maintenance");Role20(); }
                var output=new { schemaVersion=1,task="T20.2",clock="synthetic UTC origin 2026-11-17T00:00:00Z plus historical fixture elapsedMs; no wall-time sleeps",assertions=Assertions.ToArray(),
                    checksPassed=Assertions.Count,progressGate=new { name="adjacent progress under reconstructed peer states",passed=ProgressFailures.Count==0,failures=ProgressFailures.ToArray(),
                        status="deterministic conditional counterexample; not a historical claims reconstruction or a measured capacity result" },events=Events.ToArray() };
                File.WriteAllText(args[1],Json.Serialize(output));
                Console.WriteLine("T20.2 replay assertions passed: "+Assertions.Count+"; events: "+Events.Count+"; local-progress counterexamples: "+ProgressFailures.Count);
                if(RequireLocalProgress && ProgressFailures.Count!=0) {Console.Error.WriteLine("CURRENT-VERSION FAILURE: adjacent progress gate failed in "+ProgressFailures.Count+" captured snapshots under reconstructed peer states.");return 2;}
                return 0;
            }
            catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
        }
    }
}
