using System;
using System.Diagnostics;
sealed class Timing
{
    readonly object gate=new object();readonly double[] values=new double[512];long count,over50,over100;double max,last,previous;readonly bool intervals;
    public Timing(bool intervals=false){this.intervals=intervals;}
    public static double Now=>Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency;
    public void Mark(){double now=Now;lock(gate){if(previous>0)AddLocked(now-previous);previous=now;}}
    public void Add(double value){lock(gate)AddLocked(value);}
    void AddLocked(double v){values[(int)(count%values.Length)]=v;count++;last=v;if(v>max)max=v;if(v>50)over50++;if(v>100)over100++;}
    public object Snapshot(){lock(gate){int n=(int)Math.Min(count,values.Length);var sorted=new double[n];Array.Copy(values,sorted,n);Array.Sort(sorted);return new{count,lastMs=last,maxMs=max,p50Ms=n>0?sorted[(n-1)/2]:0,p95Ms=n>0?sorted[(int)((n-1)*.95)]:0,p99Ms=n>0?sorted[(int)((n-1)*.99)]:0,over50,over100};}}
}
