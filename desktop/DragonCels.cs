using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// All character poses and both gripping hands come from the approved transparent cels.
// Coordinates follow the 480 x 540 review sheet. Anchors pin each drawing to the edge.
sealed class DragonCels : FrameworkElement
{
    const double Center = 273, Edge = 521, Scale = .58;
    const int Size = 627;
    internal const double Ready = 3.94, HappyEnd = 1.95, QuietEnd = 2.73;
    static readonly Dictionary<string,int[]> Anchors = new Dictionary<string,int[]> {
        {"arm",   new[]{333,578,311,578,333,578,311,578}},
        {"wing",  new[]{327,589,306,589,327,589,306,589}},
        {"blink", new[]{322,590,322,590,322,590,322,590}},
        {"mood",  new[]{322,592,322,592,322,592,322,592}},
        {"idle",  new[]{322,590,322,590,322,590,322,590}},
        {"climb", new[]{312,575,312,566,313,578,312,577}},
        {"tap",   new[]{322,591,322,591,322,591,322,591}},
        {"yes",   new[]{322,592,322,592,322,592,322,592}},
        {"no",    new[]{322,592,322,593,322,576,309,606}},
        {"keys",  new[]{314,594,311,594,316,594,306,594}}
    };
    static readonly Dictionary<string,BitmapSource> Images = new Dictionary<string,BitmapSource>();
    static readonly RectangleGeometry Above = new RectangleGeometry(new Rect(0,0,480,Edge+.6));
    static readonly Geometry Hand = Geometry.Parse("M4 39 C4 21 21 5 44 5 C69 5 89 20 89 40 C89 61 71 65 44 65 C19 65 4 57 4 39Z");
    static readonly Geometry Star = Geometry.Parse("M0 -12 Q1 -2 10 0 Q2 1 0 12 Q-2 2 -10 0 Q-2 -2 0 -12 Z");
    static readonly Geometry Heart = Geometry.Parse("M0 9 C-23 -5 -6 -15 0 -6 C6 -15 22 -6 0 9 Z");
    static readonly Geometry Wave = Geometry.Parse("M-18 -26 Q-3 -22 5 -10 M-9 -33 Q7 -27 14 -15");
    static Pen Stroke(byte r,byte g,byte b,double width) {
        var p=new Pen(new SolidColorBrush(Color.FromRgb(r,g,b)),width) {
            StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
        p.Freeze();return p;
    }
    static readonly Pen Ink=Stroke(48,39,43,3), EdgeLight=Stroke(255,253,249,4.5);
    static readonly Pen Trim=Stroke(96,67,55,1.8), Trace=Stroke(76,55,70,2.7);
    static readonly Pen Glow=Stroke(255,247,221,2), Outer=Stroke(99,75,68,3);
    static readonly Brush Gold=new SolidColorBrush(Color.FromRgb(255,226,155));
    static readonly Brush Pink=new LinearGradientBrush(Color.FromRgb(255,216,220),Color.FromRgb(255,157,173),90);
    readonly DrawingGroup picture = new DrawingGroup();
    readonly BitmapSource palm;
    internal string Current {get;private set;}
    static BitmapSource Cel(string name)
    {
        BitmapSource img;
        if (!Images.TryGetValue(name,out img))
        {
            string group=name.Substring(0,name.Length-1);
            if(group=="mood"||group=="arm"||group=="wing"||group=="blink"){
                int index=name[name.Length-1]-'0';
                img=new CroppedBitmap(Cel(group=="mood"?"reactions":group),new Int32Rect(index%2*Size,index/2*Size,Size,Size));
                img.Freeze();Images.Add(name,img);return img;
            }
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("cel."+name)){
                if(stream==null) throw new InvalidOperationException("缺少动画帧 "+name);
                var frame=BitmapFrame.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                int expected=Char.IsDigit(name[name.Length-1])?Size:2*Size;
                if(frame.PixelWidth!=expected || frame.PixelHeight!=expected)throw new InvalidOperationException("动画帧尺寸不符");
                img=new FormatConvertedBitmap(frame,PixelFormats.Pbgra32,null,0);
                img.Freeze();
            }
            Images.Add(name,img);
        }
        return img;
    }
    public DragonCels()
    {
        Width=480; Height=540; IsHitTestVisible=false;
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        palm=new CroppedBitmap(Cel("climb0"),new Int32Rect(127,536,94,70));
        palm.Freeze();
    }
    protected override void OnRender(DrawingContext dc){dc.DrawDrawing(picture);}
    internal static double Step(double t,double a,double b)
    {
        double r=Math.Min(1,Math.Max(0,(t-a)/(b-a)));
        return r*r*(3-2*r);
    }
    static double Pulse(double t,double at,double span){return 1-Step(Math.Abs(t-at),0,span);}
    static double Accelerate(double t,double a,double b)
    {
        double k=Math.Max(0,Math.Min(1,(t-a)/(b-a)));
        return k*k;
    }
    static double Brake(double t,double a,double b){return 1-Accelerate(a+b-t,a,b);}
    static void Paw(DrawingContext d,BitmapSource hand,double x,double y,bool left,double scale)
    {
        if(y>=23)return;
        d.PushClip(new RectangleGeometry(new Rect(0,0,480,Edge+15*(1-Step(y,0,10)))));
        double k=scale*Scale;
        d.PushTransform(new TranslateTransform(x,Edge-3+y));
        d.PushTransform(new ScaleTransform(left?-k:k,k));
        d.PushTransform(new TranslateTransform(-47,-35));
        d.PushClip(Hand);d.DrawImage(hand,new Rect(0,0,94,70));
        d.Pop();d.Pop();d.Pop();d.Pop();d.Pop();
    }
    void Show(DrawingContext d,string name,double y=0,double x=0,double grip=0,double l=0,double r=0,double rim=1)
    {
        Current=name;
        int slot=2*(name[name.Length-1]-'0');
        string group=name.Substring(0,name.Length-1);
        var anchor=Anchors[group];
        double left=Center+x-anchor[slot]*Scale;
        double top=Edge+(grip>0?y:Math.Min(5,y))-anchor[slot+1]*Scale;
        d.PushClip(Above);
        d.DrawImage(Cel(name),new Rect(left,top,Size*Scale,Size*Scale));
        d.Pop();
        if(rim>0){
            var a=new Point(Center-175*rim,Edge+.1);var b=new Point(Center+175*rim,Edge-.4);
            d.PushOpacity(Math.Min(1,rim*4));d.DrawLine(EdgeLight,a,b);d.DrawLine(Ink,a,b);d.Pop();
        }
        if(grip>0){
            Paw(d,palm,Center-grip,l,true,1);Paw(d,palm,Center+grip,r,false,1);
        }else{
            bool raised=group=="arm"||(group=="mood"&&slot<4) || group=="tap" || ((group=="yes" || group=="keys") && slot>=4);
            double ax=name=="keys1"?163:name=="keys0"?217:name=="keys3"?208:name=="keys2"?221:223;
            double bx=name=="keys1"?459:name=="keys0"?413:420;
            if(group=="arm"||group=="wing"){ax=anchor[slot]-99;bx=anchor[slot]+98;}
            Paw(d,palm,left+ax*Scale,-4.4,true,1.015);
            if(!raised)Paw(d,palm,left+bx*Scale,-4.4,false,1.015);
        }
    }
    void Climb(DrawingContext d,double t)
    {
        if(t<1.13){
            double l=35-37.5*Brake(t,.05,.19)+2.5*Step(t,.19,.25);
            double r=34-36.4*Brake(t,.19,.35)+2.4*Step(t,.35,.43);
            double y=235-95*Brake(t,.25,.51)+4*Step(t,.51,.61)-144*Step(t,.61,.94)+3*Step(t,1.07,1.14);
            Show(d,"climb0",y,-9+4*Step(t,0,.6)+5*Step(t,.6,.95),80,l,r,Step(t,0,.22));
        }else if(t<1.38)Show(d,"climb1",54-28*Brake(t,1.13,1.23)+17*Step(t,1.23,1.38),0,80);
        else if(t<1.68)Show(d,"climb2",84*(1-Brake(t,1.38,1.57))+5*Step(t,1.57,1.68),0,80);
        else if(t<1.79)Show(d,"climb3",5*(1-Step(t,1.68,1.79)),0,80);
        else if(t<1.92)Show(d,"keys1",1+3*Pulse(t,1.89,.10));
        else Show(d,"idle0",6*Pulse(t,1.96,.10));
    }
    static void Spark(DrawingContext d,Geometry g,Brush fill,double x,double y,double size)
    {
        if(size<.01)return;
        d.PushTransform(new TranslateTransform(x,y));d.PushTransform(new ScaleTransform(size/10,size/10));
        d.DrawGeometry(fill,Trim,g);d.Pop();d.Pop();
    }
    static void Tap(DrawingContext d,double age)
    {
        if(age<0||age>.34)return;
        double p=age/.34,r=29+32*(2*p-p*p);
        d.PushOpacity(1-Step(p,.28,1));d.PushTransform(new TranslateTransform(Center+126*Scale,Edge-151*Scale));
        d.DrawEllipse(null,Outer,new Point(),r,r);d.DrawEllipse(null,Glow,new Point(),r,r);
        foreach(double angle in new[]{-2.68,-1.95,-1.1,-.34,.32,1.3,2.65}){
            double start=32+p*31,end=start+10*(1-p)+1;
            var a=new Point(Math.Cos(angle)*start,Math.Sin(angle)*start);
            var b=new Point(Math.Cos(angle)*end,Math.Sin(angle)*end);
            d.DrawLine(Trace,a,b);d.DrawLine(Glow,a,b);
        }
        Spark(d,Star,Gold,r*.82+5,-r*.87-7,11*(1-p*.65));d.Pop();d.Pop();
    }
    sealed class Track
    {
        readonly double[] times;
        readonly string[] names;
        public Track(double[] at,string list){times=at;names=list.Split(' ');}
        public string At(double t){int i=0;while(i+1<times.Length && t>=times[i+1])i++;return names[i];}
    }
    static readonly Track Knock=new Track(new[]{0d,2.05,2.13,2.20,2.30,2.36,2.47,2.54,2.70,2.76,2.88,2.96,3.04,3.11,3.20,3.25,3.29,3.34,3.39,3.44,3.49,3.54,3.60,3.67,3.76},
        "idle0 tap0 keys2 tap1 tap2 tap3 tap2 tap1 tap2 tap3 tap2 tap1 keys2 tap0 idle0 blink0 blink1 idle1 blink1 blink0 idle0 blink2 idle2 blink3 idle3");
    static readonly Track Bye=new Track(new[]{0d,.20,.37,.45,.52,.64,.71,.81,.88,1.00,1.07,1.15},
        "yes0 yes1 yes2 yes3 keys3 yes3 yes2 yes3 keys3 yes3 yes2 yes1");
    static readonly Track Nod=new Track(new[]{0d,.39,.56,.86,.99,1.205},"no0 no1 no2 no1 no0 no1");
    void Ask(DrawingContext d,double t)
    {
        if(t<2.04){Climb(d,t);return;}
        if(t>=3.93){Follow(d,Rest(t-3.93),t,t-3.93,0);return;}
        double kick=Pulse(t,2.405,.106)+Pulse(t,2.8,.102);
        Show(d,Knock.At(t),3*kick+3*Pulse(t,3.23,.13),-2*kick);
        Tap(d,t-2.36);Tap(d,t-2.76);
    }
    static readonly double[,] Sparkles={{108,323,0,11},{146,265,.12,7},{431,352,.28,10},{393,247,.07,8},{127,395,.23,7}};
    void Happy(DrawingContext d,double t)
    {
        if(t<1.2){
            double dy=5*Pulse(t,.12,.12)+2*Pulse(t,.34,.12)+5*Pulse(t,.72,.18)+4*Pulse(t,1.07,.15);
            Show(d,Bye.At(t),dy,.8*Math.Sin(t*10));
        }else{
            double drop=1+12*Step(t,1.2,1.3)-13*Brake(t,1.3,1.395)+380*Accelerate(t,1.395,1.785);
            Show(d,"yes1",drop,-9*Step(t,1.45,1.78),t<1.405?0:58,
                 36*Accelerate(t,1.45,1.58),36*Accelerate(t,1.40,1.53),1-Step(t,1.73,1.91));
        }
        HappyFx(d,t);
    }
    static void HappyFx(DrawingContext d,double t){
        if(t>.07&&t<1.47){
            double p=(t-.07)/1.4;
            d.PushOpacity(Step(p,0,.13)*(1-Step(p,.6,1)));
            Spark(d,Heart,Pink,345+18*Math.Sin(p*2.5),264-125*(2*p-p*p),(11+4*Pulse(p,.24,.22))*(1-.27*p));
            for(int i=0;i<Sparkles.GetLength(0);i++){
                double a=(p-Sparkles[i,2])/.75;
                if(a>0&&a<1)Spark(d,Star,Gold,Sparkles[i,0]+4*Math.Sin(a*3),Sparkles[i,1]-45*a,
                                  Sparkles[i,3]*Math.Pow(Math.Sin(Math.PI*a),.42));
            }
            d.Pop();
        }
        if(t>.45&&t<1.13){
            d.PushOpacity(Math.Sin(((t-.45)/.37%1)*Math.PI));
            d.PushTransform(new TranslateTransform(409,393));d.DrawGeometry(null,Trace,Wave);d.Pop();d.Pop();
        }
        if(t>=1.51&&t<1.92){
            double p=(t-1.51)/.41;
            d.PushOpacity(.86*Math.Sin(p*Math.PI));
            Spark(d,Star,Gold,Center+150-25*p,Edge-80+42*p,6.2);
            Spark(d,Star,Gold,Center-130+24*p,Edge-64+29*p,4.7);d.Pop();
        }
    }
    void Quiet(DrawingContext d,double t)
    {
        if(t<1.33){
            double dip=5*Step(t,0,.22)-3*Step(t,.22,.4)+3*Step(t,.4,.53)-2*Pulse(t,.60,.07);
            Show(d,Nod.At(t),dip+43*Accelerate(t,1.12,1.33),0,t<=1.14?0:58+8*Step(t,1.14,1.37));
        }else{
            double y=-33+34*Step(t,1.33,1.57)+3*Step(t,1.57,1.78)-4*Step(t,1.78,1.88)+12*Accelerate(t,1.88,2.02)
                +176*Math.Max(0,Math.Min(1,(t-2.02)/.33))+36*Brake(t,2.35,2.47)+28*Step(t,2.47,2.57);
            if(t<1.53)Show(d,"no1",Math.Min(0,y)+81,0,65);
            else Show(d,"no3",y,4*Step(t,1.91,2.51),66,
                 -1.7*Step(t,2.03,2.15)+32.7*Accelerate(t,2.15,2.27),
                 -2*Step(t,2.16,2.29)+34*Accelerate(t,2.29,2.41),1-Step(t,2.42,2.67));
        }
    }
    // Reactions only select artwork. Never use a message to signal a verdict.
    internal static string Mood(ref string line)
    {
        string tag="";
        if(line.StartsWith("[",StringComparison.Ordinal)){
            int end=line.IndexOf(']');
            if(end>1&&end<=6){
                tag=line.Substring(1,end-1);
                if(tag=="专注"||tag=="思考"||tag=="疑惑"||tag=="发现"||tag=="开心"||tag=="受阻"||tag=="等待")
                    line=line.Substring(end+1).Trim();
                else tag="";
            }
        }
        if(Has(line,"未成功","没成功","失败","未通过","不通过","出错","无法","不一致","没找到","未找到","受阻","超时","错误","failed","error","not found"))return "受阻";
        if(Has(line,"尚未","还没","未完成","没有","是否","能否","？","?","not yet"))return "疑惑";
        if(tag!="")return tag;
        if(Has(line,"等待","等一下","加载中","重连","waiting","loading"))return "等待";
        if(Has(line,"成功","通过了","完成了","搞定","一致了","算好了","passed","success"))return "开心";
        if(Has(line,"找到","发现","看到了","显示的是","found"))return "发现";
        if(Has(line,"检查","核对","分析","想想","确认","checking"))return "思考";
        return "专注";
    }
    static bool Has(string text,params string[] words){
        foreach(var w in words)if(text.IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0)return true;
        return false;
    }
    // Each edge is an actual drawn in-between. Reverse only to the common pose
    // when a new line arrives mid-gesture. Never crossfade two faces.
    static readonly Dictionary<string,string> PoseParent=PoseTree();
    static Dictionary<string,string> PoseTree(){
        var map=new Dictionary<string,string>();
        foreach(string route in new[]{
            "idle0 tap0 arm0 arm1 mood0",
            "idle0 tap0 keys2 arm2 arm3 mood1",
            "idle0 tap0 keys2 yes2 yes3 keys3",
            "idle0 wing0 wing1 mood2",
            "idle0 wing2 wing3 mood3",
            "idle0 blink0 blink1 idle1",
            "idle0 blink2 idle2 blink3 idle3 keys0"
        }){
            var cells=route.Split(' ');
            for(int i=1;i<cells.Length;i++)map[cells[i]]=cells[i-1];
        }
        return map;
    }
    static string Next(string from,string target){
        if(from==target)return target;
        string node=target,up;
        while(PoseParent.TryGetValue(node,out up)){
            if(up==from)return node;
            node=up;
        }
        return from!=null&&PoseParent.TryGetValue(from,out up)?up:"idle0";
    }
    // Rest is an independent clock, not restarted by every new progress message.
    static string Rest(double t){
        double cycle=t%10.6;
        if(cycle<1.24)return "idle3";
        if((cycle>2.1&&cycle<2.26)||(cycle>7.4&&cycle<7.55))return "idle1";
        if(cycle>3.35&&cycle<3.83)return "wing0";
        if(cycle>5.1&&cycle<6.52)return "idle2";
        if(cycle>8.5&&cycle<8.91)return "wing0";
        return "idle0";
    }
    double lastStep=-1,phaseStart=-1;
    string lastMood;
    internal bool Moving {get;private set;}
    void Follow(DrawingContext dc,string goal,double clock,double time,double nod){
        if(clock<lastStep)lastStep=-1;
        double interval=(goal=="idle1"||Current=="idle1"||Current=="blink1"||Current=="blink0")?.036:.061;
        string frame=Current;
        if(frame==null||clock-lastStep>=interval){
            frame=Next(frame,goal);
            if(frame!=Current)lastStep=clock;
        }
        Moving=frame!=goal;
        double breath=2.1+1.75*Math.Cos(time*2.23)+.35*Math.Sin(time*4.46);
        // Keep the paws in screen coordinates while the shoulders settle.
        Show(dc,frame,breath+nod,.52*Math.Sin(time*1.56));
    }
    internal void React(string mood,double t,double age,bool reduced){
        if(reduced){Draw(4,null);return;}
        if(mood!=lastMood){phaseStart=age;lastMood=mood;}
        double since=age-phaseStart;
        string goal="idle0";
        if(mood=="专注"||t>2.35)goal=Rest(age+1.6);
        else if(t<1.64){
            switch(mood){
                case "思考":goal="mood0";break;
                case "疑惑":goal=since>1.01&&since<1.18?"arm3":"mood1";break;
                case "发现":goal=since>1.15?"wing1":"mood2";break;
                case "开心":goal=since>.93&&since<1.15?"yes3":"yes2";break;
                case "受阻":goal="mood3";break;
                case "等待":goal="idle3";break;
            }
        }
        using(var dc=picture.Open()){
            Follow(dc,goal,age,age+1.6,1.2*Pulse(since,.36,.32));
            if(mood=="发现"&&Current=="mood2")Spark(dc,Star,Gold,Center+133,261,12*Pulse(since,.74,.42));
            if(mood=="开心"&&since>0)HappyFx(dc,since);
        }
    }
    internal void Draw(double t,bool? choice)
    {
        using(var dc=picture.Open()){
            if(!choice.HasValue)Ask(dc,t);
            else if(choice.Value)Happy(dc,t);
            else Quiet(dc,t);
        }
    }
}
