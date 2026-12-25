using StrmAssistant.Common.OfflineMarkers;
using F=StrmAssistant.Common.OfflineMarkers.Fingerprint;

static void Assert(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
const int rate=F.SampleRate;
static short[] Signal(int sec,int seed)
{
    var rand=new Random(seed);
    var output=new short[sec*rate];
    // Synthetic engineering stimulus: colored, randomly changing noise, not music.
    var state=new double[8];
    var gains=new double[8];
    double[] coef={.001,.006,.02,.05,.12,.25,.5,.85};
    for(int i=0;i<output.Length;i++)
    {
        if(i%(rate/2)==0)for(int b=0;b<8;b++)gains[b]=Math.Pow(10,rand.NextDouble()*2-1);
        double noise=rand.NextDouble()*2-1, sum=0,prev=noise;
        for(int b=0;b<8;b++){state[b]+=coef[b]*(noise-state[b]);sum+=(prev-state[b])*gains[b];prev=state[b];}
        output[i]=(short)Math.Clamp(sum*1100,-30000,30000);
    }
    return output;
}
static byte[] Pcm(params short[][] parts)
{
    var a=parts.SelectMany(x=>x).ToArray();var bytes=new byte[a.Length*2];Buffer.BlockCopy(a,0,bytes,0,bytes.Length);return bytes;
}
static F.Frame[] Convert(params short[][] parts)=>F.FromPcm(Pcm(parts),CancellationToken.None);
static short[] Gain(short[] a,double gain)=>a.Select(x=>(short)(x*gain)).ToArray();
static List<F.Match> Match(F.Frame[] a,F.Frame[] b,bool tail=false)=>F.MatchPair(a,b,360*F.FramesPerSecond,tail,CancellationToken.None);
var intro=Signal(34,42);var credit=Signal(29,97);
var a=Convert(Signal(12,1),intro,Signal(29,2));
var b=Convert(Signal(19,3),Gain(intro,.65),Signal(29,4));
var c=Convert(Signal(8,5),Gain(intro,.8),Signal(29,6));
var ab=Match(a,b);var ac=Match(a,c);
Console.WriteLine("matches "+string.Join(";",ab.Select(x=>$"{x.A.Start/(double)F.FramesPerSecond}-{x.A.End/(double)F.FramesPerSecond} / {x.B.Start/(double)F.FramesPerSecond}-{x.B.End/(double)F.FramesPerSecond}")));
Assert(ab.Any(m=>Math.Abs(m.A.Start-96)<=4&&Math.Abs(m.A.End-368)<=4),"offset and gain invariant");
var votes=ab.Select(x=>new F.Vote(1,x.A)).Concat(ac.Select(x=>new F.Vote(2,x.A)));
var consensus=F.Consensus(votes);
Assert(consensus.HasValue && Math.Abs(consensus.Value.Start-96)<=4,"3 episode consensus");
Assert(!F.Consensus(ab.Select(x=>new F.Vote(1,x.A))).HasValue,"one peer cannot qualify");
var aTail=Convert(Signal(25,11),credit,new short[rate]);
var bTail=Convert(Signal(39,12),Gain(credit,.75),new short[rate*2]);
Assert(Match(aTail,bTail,true).Any(),"credits match terminal window");
Assert(!Match(aTail,Convert(Signal(39,13),credit,Signal(13,14)),true).Any(),"post credits dialogue blocks terminal credit marker");
Assert(!Match(aTail,Convert(Signal(39,13),credit,Signal(2,14)),true).Any(),"short audible post credits blocks marker");
Assert(!Match(Convert(intro),Convert(Gain(intro,.8))).Any(),"truncated head window does not qualify");
Assert(!Match(Convert(credit,new short[rate]),Convert(credit,new short[rate]),true).Any(),"truncated tail start does not qualify");
Assert(!Match(Convert(new short[rate*40]),Convert(new short[rate*50])).Any(),"silence does not match");
Assert(!Match(Convert(Signal(70,99)),Convert(Signal(70,100))).Any(),"unrelated noise");
var ambiguous=new[]{new F.Vote(1,new F.Segment(10,210)),new F.Vote(2,new F.Segment(11,210)),new F.Vote(1,new F.Segment(300,510)),new F.Vote(2,new F.Segment(301,510))};
Assert(!F.Consensus(ambiguous).HasValue,"two distinct repeated sequences are ambiguous");
var bShift=Convert(Signal(19,3),new short[rate/8],Gain(intro,.65),Signal(29,4));
Assert(Match(a,bShift).Any(),"fractional frame offset");
var token=new CancellationToken(true);
try{F.MatchPair(a,b,360*F.FramesPerSecond,false,token);throw new Exception("cancel ignored");}catch(OperationCanceledException){Console.WriteLine("PASS cancellation");}
var tmp=Directory.CreateTempSubdirectory("offline-fp-test-");
try
{
    var cache=new FingerprintCache(tmp.FullName);
    var id=FingerprintCache.Key("local-item","local-target",90,90);
    cache.Write(1,id,a,b);
    Assert(cache.TryRead(1,id,out var readA,out var readB)&&readA.Length==a.Length&&readB.Length==b.Length&&readA.Select(x=>x.Bits).SequenceEqual(a.Select(x=>x.Bits)),"cache stores fingerprints only");
    Assert(!cache.TryRead(1,FingerprintCache.Key("changed-item","local-target",90,90),out _,out _),"changed source invalidates cache");
    File.WriteAllBytes(Path.Combine(tmp.FullName,"1.fp"),new byte[]{1,0,0,0,255});
    Assert(!cache.TryRead(1,id,out _,out _),"corrupt cache ignored");
}
finally{tmp.Delete(true);}
var progress=new OfflineMarkerProgress{Total=10586};
Assert(progress.Percent(.35)>0 && progress.Percent(.35)<.01,"large library partial window progress");
progress.Advance(.7);
double first=progress.Percent();
Assert(first>0 && first<.01,"first probe updates before first cohort completes");
progress.Advance(1); // failed/unavailable episode accounts for one full unit
Assert(progress.Percent()>first,"failed episode advances estimate");
double matching=progress.Percent(.05);
Assert(progress.Percent(0)>=matching,"estimate never moves backwards");
var small=new OfflineMarkerProgress{Total=4};
small.Advance(3*.7+1);
Assert(Math.Abs(small.Percent()-77.5)<.001,"probe and failed units accurately weighted");
small.Advance(3*.2);small.Advance(3*.1);
Assert(small.Percent()<100 && small.Percent(completed:true)==100,"100 only when actually finished");
if(args.Length>0)
{
    Directory.CreateDirectory(args[0]);
    for(int i=0;i<4;i++)
    {
        var prefix=Signal(10+i*3,110+i);
        var remainder=Signal(125-i*3,210+i);
        var post=i==3?Signal(15,600):new short[rate*2];
        var audio=Pcm(prefix,Gain(intro,1-i*.1),remainder,Gain(credit,.9),post);
        File.WriteAllBytes(Path.Combine(args[0],$"ep{i+1}.pcm"),audio);
    }
}
