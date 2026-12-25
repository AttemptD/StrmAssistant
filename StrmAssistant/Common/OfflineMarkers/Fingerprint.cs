using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace StrmAssistant.Common.OfflineMarkers
{
    // Gain-insensitive time-local spectral comparisons, not stored audio.
    internal static class Fingerprint
    {
        public const int SampleRate = 8192, SamplesPerFrame = 2048, FramesPerSecond = 8, Hop = SampleRate / FramesPerSecond;
        internal readonly struct Frame
        {
            public readonly ulong Bits;
            public readonly bool Valid;
            public Frame(ulong bits, bool valid) { Bits = bits; Valid = valid; }
        }
        public static Frame[] FromPcm(byte[] pcm, CancellationToken token)
        {
            var count = Math.Max(0, 1 + (pcm.Length / 2 - SamplesPerFrame) / Hop);
            if (pcm.Length < SamplesPerFrame * 2) return Array.Empty<Frame>();
            var frames = new Frame[count];
            var re = new double[SamplesPerFrame]; var im = new double[SamplesPerFrame];
            var bands = new double[24];
            var window = Enumerable.Range(0, SamplesPerFrame).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (SamplesPerFrame - 1))).ToArray();
            var edges = Enumerable.Range(0, 25).Select(i => (int)Math.Round(20 * Math.Pow(45, i / 24.0))).ToArray();
            for (var f = 0; f < count; f++)
            {
                token.ThrowIfCancellationRequested();
                double power = 0;
                for (int i = 0; i < SamplesPerFrame; i++)
                {
                    var offset = 2 * (f * Hop + i);
                    double x = (short)(pcm[offset] | pcm[offset+1] << 8) / 32768.0;
                    power += x*x;
                    re[i] = x * window[i]; im[i] = 0;
                }
                if (power / SamplesPerFrame < 1e-6) continue; // silence never matches silence
                Fft(re, im);
                double total = 0, max = 0;
                for (int k = 0; k < bands.Length; k++)
                {
                    double e = 0;
                    for(int j=edges[k]; j<edges[k+1]; j++) e += re[j]*re[j]+im[j]*im[j];
                    total += e; max = Math.Max(e,max);
                    bands[k] = Math.Log(1e-12+e/(edges[k+1]-edges[k]));
                }
                if (total <= 1e-9 || max/total > .85) continue; // flat single-tone and silence not evidence
                ulong bits = 0; int bit = 0;
                for(int d=1; d<=3; d++)
                    for(int i=0; i<24-d; i++,bit++)
                    {
                        if(bit>=63) break;
                        if(bands[i] > bands[i+d]) bits |= 1UL<<bit;
                    }
                frames[f]=new Frame(bits,true);
            }
            return frames;
        }
        private static void Fft(double[] re, double[] im)
        {
            int n=re.Length;
            for(int i=1,j=0;i<n;i++)
            {
                int bit=n>>1;
                for(; (j&bit)!=0; bit>>=1) j^=bit;
                j^=bit;
                if(i<j) { (re[i],re[j])=(re[j],re[i]); (im[i],im[j])=(im[j],im[i]); }
            }
            for(int len=2;len<=n;len<<=1)
            {
                double angle=-2*Math.PI/len,wr=Math.Cos(angle),wi=Math.Sin(angle);
                for(int i=0;i<n;i+=len)
                {
                    double ur=1,ui=0;
                    for(int j=0;j<len/2;j++)
                    {
                        int a=i+j,b=a+len/2;
                        double vr=re[b]*ur-im[b]*ui,vi=re[b]*ui+im[b]*ur;
                        re[b]=re[a]-vr; im[b]=im[a]-vi; re[a]+=vr; im[a]+=vi;
                        double tr=ur*wr-ui*wi; ui=ur*wi+ui*wr; ur=tr;
                    }
                }
            }
        }
        internal readonly struct Segment
        {
            public readonly int Start, End;
            public int Length => End-Start;
            public Segment(int start,int end){Start=start;End=end;}
        }
        internal sealed class Match
        {
            public Segment A, B;
            public int Good;
        }
        private static bool Similar(Frame a, Frame b) => a.Valid && b.Valid && BitOperations.PopCount(a.Bits^b.Bits)<=8;
        // Examine offset diagonals; bounded windows and per-season cohorts bound CPU.
        // A match must be long, dense, and spectrally changing, not a repeated static tone.
        public static List<Match> MatchPair(Frame[] a,Frame[] b,int maxLength,bool credits,CancellationToken token, Action<double> progress = null)
        {
            const int min=20*FramesPerSecond, gap=6; // < 1 sec mismatch tolerated
            var results=new List<Match>();
            for(int offset= -a.Length+min;offset<=b.Length-min;offset++)
            {
                if((offset&31)==0)
                {
                    token.ThrowIfCancellationRequested();
                    progress?.Invoke((offset+a.Length-min)/(double)Math.Max(1,a.Length+b.Length-2*min));
                }
                int first=Math.Max(0,-offset),last=Math.Min(a.Length,b.Length-offset);
                int anchors=0;
                for(int i=first;i<last;i+=4)
                    if(Similar(a[i],b[i+offset]) && ++anchors>=min/8)break;
                if(anchors<min/8)continue;
                int start=-1,good=0,previous=-1,changes=0;
                for(int i=first;i<last;i++)
                {
                    if(Similar(a[i],b[i+offset]))
                    {
                        if(start<0){start=i;good=0;changes=0;}
                        if(previous>=start && BitOperations.PopCount(a[i].Bits^a[previous].Bits)>=5)changes++;
                        previous=i; good++;
                    }
                    if(i==last-1 || (start>=0 && i-previous>gap))
                    {
                        if(start>=0)
                        {
                            int end=previous+1,len=end-start;
                            if(len>=min && len<=maxLength && good>=len*.87 && changes>=len*.15 &&
                                (credits ? (start>=FramesPerSecond && start+offset>=FramesPerSecond &&
                                    Terminal(a,end) && Terminal(b,end+offset)) :
                                    (a.Length-end>=FramesPerSecond && b.Length-(end+offset)>=FramesPerSecond)))
                                results.Add(new Match{A=new Segment(start,end),B=new Segment(start+offset,end+offset),Good=good});
                        }
                        start=-1;previous=-1;
                    }
                }
            }
            // Similar offset variants are not independent evidence. Disjoint strong
            // sequences remain distinct so a recap + intro cannot silently be guessed.
            var best=new List<Match>();
            foreach(var r in results.OrderByDescending(x=>x.Good))
            {
                if(best.Any(x=>Overlap(x.A,r.A)>=Math.Min(x.A.Length,r.A.Length)*.65 &&
                               Overlap(x.B,r.B)>=Math.Min(x.B.Length,r.B.Length)*.65))continue;
                best.Add(r);
                if(best.Count>=4)break;
            }
            progress?.Invoke(1);
            return best;
        }
        private static bool Terminal(Frame[] frames,int end)
        {
            if(frames.Length-end>3*FramesPerSecond)return false;
            // Allow a brief fade/silence, not distinct audible post-credit content.
            int audible=0;
            for(int i=end;i<frames.Length;i++)if(frames[i].Valid)audible++;
            return audible<=FramesPerSecond/2;
        }
        private static int Overlap(Segment a,Segment b)=>Math.Max(0,Math.Min(a.End,b.End)-Math.Max(a.Start,b.Start));
        internal readonly struct Vote
        {
            public readonly int Peer;
            public readonly Segment Segment;
            public Vote(int peer,Segment segment){Peer=peer;Segment=segment;}
        }
        public static Segment? Consensus(IEnumerable<Vote> votes)
        {
            var all=votes.ToList();
            var candidates=new List<Segment>();
            foreach(var v in all)
            {
                // Require closely aligned starts AND ends from distinct episodes.
                var group=all.Where(x=>Math.Abs(x.Segment.Start-v.Segment.Start)<=2*FramesPerSecond && Math.Abs(x.Segment.End-v.Segment.End)<=2*FramesPerSecond)
                    .GroupBy(x=>x.Peer).Select(g=>g.First()).ToList();
                if(group.Count<2)continue;
                var intersection=new Segment(group.Max(x=>x.Segment.Start),group.Min(x=>x.Segment.End));
                if(intersection.Length<20*FramesPerSecond)continue;
                if(!candidates.Any(x=>Overlap(x,intersection)>=Math.Min(x.Length,intersection.Length)*.8))
                    candidates.Add(intersection);
            }
            return candidates.Count==1 ? candidates[0] : (Segment?)null;
        }
    }
}
