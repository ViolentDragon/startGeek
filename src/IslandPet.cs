using System;
using System.Windows;
using System.Windows.Media;

namespace Qige
{
    // A small side-view puppet. All painted parts are frozen once and reused in every pose.
    internal sealed class IslandPet : FrameworkElement
    {
        internal readonly int Choice;
        private readonly Drawing body, head, eyes, tail, frontLeg, backLeg;
        private readonly DrawingGroup companion;
        private readonly Brush shadow;
        private readonly string coat, shade, light, ink;
        private readonly TranslateTransform travelOffset=new TranslateTransform(), jump=new TranslateTransform();
        private readonly ScaleTransform facing=new ScaleTransform(), eyelids=new ScaleTransform();
        private readonly RotateTransform tailAngle=new RotateTransform(0,17,32), nod=new RotateTransform(0,42,29);
        private readonly RotateTransform step=new RotateTransform(), opposite=new RotateTransform(), paw=new RotateTransform();
        private readonly TranslateTransform companionOffset=new TranslateTransform();
        private readonly EllipseGeometry footprint=new EllipseGeometry(new Point(31,49),18,1.7);

        public IslandPet(int choice)
        {
            Choice = choice;
            Width = 110; Height = 54;
            string[][] colors = {
                new[]{"#535879","#383C58","#DDDFF0","#272B41"},
                new[]{"#FFD266","#D99A41","#FFF1B0","#714E36"},
                new[]{"#FFF5E7","#DBCCDC","#F5D6C0","#635469"},
                new[]{"#91A9C2","#617B97","#EFF4FA","#34465E"},
                new[]{"#FFBD99","#D98E73","#FFF0D8","#724E53"}
            };
            bool xiaohei=choice==IslandMascot.LuoXiaoheiChoice;
            var palette=xiaohei ? new[]{"#101010","#202020","#F8F8F8","#565656"} : colors[choice];
            coat=palette[0]; shade=palette[1]; light=palette[2]; ink=palette[3];
            shadow=Paint(xiaohei ? "#66222222" : "#66414E68");
            body=Draw(Body); head=Draw(Head); eyes=Draw(Eyes); tail=Draw(Tail);
            frontLeg=Draw(d=>Leg(d,false)); backLeg=Draw(d=>Leg(d,true));
            if(xiaohei)
            {
                companion=new DrawingGroup { Transform=companionOffset };
                companion.Children.Add(Draw(XiaoheiCompanion));
            }
            facing.CenterX=xiaohei ? 34.5 : 32;
            eyelids.CenterY=xiaohei ? 23 : 20.5;
            Pose(0);
        }

        // WPF retains the drawing commands. Animate their transforms in place.
        internal void Pose(double seconds)
        {
            const double halfCycle=4.4;
            double phase=seconds%(halfCycle*2), beat=phase%halfCycle;
            bool left=phase>=halfCycle;
            double progress=Math.Max(0,Math.Min(1,(beat-0.18)/2.55));
            double travel=progress-Math.Sin(progress*2*Math.PI)/(2*Math.PI);
            double stride=Math.Sin(progress*6*Math.PI);
            double play=beat>2.83 && beat<3.83 ? Math.Sin((beat-2.83)*Math.PI) : 0;
            bool xiaohei=Choice==IslandMascot.LuoXiaoheiChoice;
            double hop=Choice==2 || Choice==1 ? 5.8*play : 1.6*play;
            double lift=Math.Abs(stride)*(Choice==2 ? 2.7 : 1.6)+hop;
            double x=(xiaohei ? 5 : 4)+(xiaohei ? 32 : 43)*(left ? 1-travel : travel);
            travelOffset.X=x;
            footprint.RadiusX=18-hop;
            facing.ScaleX=left ? -1 : 1;
            jump.Y=-lift;
            double swing=(Choice==3 ? 37 : 29)*stride;
            step.Angle=swing;
            opposite.Angle=-swing;
            paw.Angle=-swing-(Choice==0 || Choice==4 || xiaohei ? 56*play : 0);
            tailAngle.Angle=7*Math.Sin(seconds*4.7)+(Choice==3 ? -14 : 17)*play;
            if(companion!=null)
            {
                companion.Opacity=play>0.04 ? Math.Min(1,play*5) : 0;
                companionOffset.X=-2*play;
                companionOffset.Y=-5*play;
            }
            nod.Angle=2.7*stride+(Choice==3 ? -17 : xiaohei ? 4 : 8)*play;
            eyelids.ScaleY=Math.Min(1,0.10+Math.Abs(beat-3.53)*10);
        }

        protected override void OnRender(DrawingContext d)
        {
            d.PushTransform(travelOffset);
            d.DrawGeometry(shadow,null,footprint);
            d.PushTransform(facing);
            d.PushTransform(jump);
            DrawLeg(d,22,38,opposite,backLeg);
            DrawLeg(d,43,38,step,backLeg);
            d.PushTransform(tailAngle);
            d.DrawDrawing(tail); d.Pop();
            if(companion!=null) d.DrawDrawing(companion);
            d.DrawDrawing(body);
            DrawLeg(d,19,37,step,frontLeg);
            DrawLeg(d,39,37,paw,frontLeg);
            d.PushTransform(nod);
            d.DrawDrawing(head);
            d.PushTransform(eyelids);
            d.DrawDrawing(eyes);
            d.Pop(); d.Pop(); d.Pop(); d.Pop(); d.Pop();
        }

        private static void DrawLeg(DrawingContext d,double x,double y,RotateTransform angle,Drawing part)
        {
            d.PushTransform(new TranslateTransform(x,y));
            d.PushTransform(angle); d.DrawDrawing(part);
            d.Pop(); d.Pop();
        }

        private static Drawing Draw(Action<DrawingContext> paint)
        {
            var group=new DrawingGroup();
            using(var d=group.Open()) paint(d);
            group.Freeze(); return group;
        }
        private static SolidColorBrush Paint(string hex)
        {
            var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush;
        }
        private static void Path(DrawingContext d,string shape,string fill,string stroke=null,double width=1.25)
        {
            var pen=stroke==null ? null : new Pen(Paint(stroke),width) {
                LineJoin=PenLineJoin.Round, StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
            d.DrawGeometry(fill==null ? null : Paint(fill),pen,Geometry.Parse(shape));
        }
        private static void Dot(DrawingContext d,double x,double y,double rx,double ry,string fill)
        { d.DrawEllipse(Paint(fill),null,new Point(x,y),rx,ry); }

        private void Leg(DrawingContext d,bool far)
        {
            string color=far ? shade : coat;
            if(Choice==IslandMascot.LuoXiaoheiChoice)
                Path(d,"M-3,-2 Q0,-4 3,0 L3,5 Q6,6 6,8 Q6,10 1,10 Q-4,10 -4,7 Z",color,ink,0.75);
            else if(Choice==1)
            {
                Path(d,"M-2,0 L2,0 L3,8 L-1,8 Z",color,ink);
                Path(d,"M-2,7 Q0,6 2,7 Q6,6 7,10 Q7,12 4,12 L-2,12 Z",ink);
            }
            else
            {
                Path(d,"M-3,-2 Q1,-3 3,0 L2.5,6 Q7,7 6,10 Q5,12 -2,11 Q-4,10 -3.5,6 Z",color,ink);
                Path(d,"M-3,8 Q1,9 3,7.5 Q6,7.5 6,10 Q6,12 -1,11 Q-3,11 -3,8 Z",Choice==2 ? ink : far ? shade : light);
            }
        }
        private void Tail(DrawingContext d)
        {
            if(Choice==IslandMascot.LuoXiaoheiChoice)
                Path(d,"M20,37 C14,40 5,37 2,33 C-2,28 0,21 5,19 C8,18 9,21 6,22 C3,24 4,28 7,30 C10,33 15,33 20,31 Z",coat,ink,0.9);
            else if(Choice==1)
            {
                Path(d,"M21,28 Q13,32 12,24 Q10,20 8,23 Q7,28 10,32 Q14,38 22,33 Z",coat,ink);
                Dot(d,10,21,2,2,light);
            }
            else if(Choice==2)
            {
                Path(d,"M19,30 C14,24 10,26 10,29 C4,29 5,37 11,37 Q18,39 20,34 Z",light,ink);
            }
            else if(Choice==3)
            {
                Path(d,"M21,34 C13,34 11,27 4,26 Q6,29 3,31 L1,38 L6,36 Q15,46 23,37 Z",shade,ink);
                Path(d,"M4,26 Q10,27 12,31 L9,32 L11,35 L6,33 L2,37 L4,31 Z",light);
            }
            else
            {
                Path(d,"M19,36 C10,42 3,35 4,26 C5,19 3,18 4,15 C6,11 11,14 11,20 C11,26 8,31 13,32 Q16,33 19,30 Z",coat,ink);
                Path(d,"M4,20 Q4,18 4,15 C6,11 11,14 11,20 Q8,22 4,20 Z",Choice==4 ? light : "#9097BF");
            }
        }
        private void Body(DrawingContext d)
        {
            if(Choice==IslandMascot.LuoXiaoheiChoice)
            {
                Path(d,"M15,34 C16,27 23,24 31,25 C41,25 47,31 46,37 C45,42 37,44 28,43 C18,43 14,39 15,34 Z",coat,ink,0.9);
                return;
            }
            if(Choice==1)
            {
                Path(d,"M24,17 Q30,14 36,17 Q41,14 47,17 L49,32 Q48,40 42,41 L24,40 Q19,39 20,34 L20,22 Q20,18 24,17 Z",coat,ink);
                Path(d,"M20,33 Q32,36 48,32 L47,38 Q34,43 21,38 Z","#77A7B0",ink);
                Dot(d,25,28,2.4,1.9,shade); Dot(d,29,21,1.5,1.7,shade);
                return;
            }
            if(Choice==2)
            {
                Path(d,"M14,35 C9,31 12,25 16,25 C15,20 21,17 25,19 C29,14 34,16 37,19 C44,17 49,21 48,26 C55,29 53,36 49,38 C47,45 41,44 38,43 C33,47 27,43 25,43 C18,46 13,42 14,35 Z",coat,ink);
                Path(d,"M18,28 Q18,24 22,24 M24,22 Q27,19 30,22 M19,36 Q20,39 24,38",null,shade,1.5);
                return;
            }
            Path(d,"M14,31 C16,24 23,23 31,24 Q39,25 43,23 Q51,25 50,32 C48,39 44,42 36,42 L24,42 Q13,42 14,31 Z",coat,ink);
            Path(d,"M23,37 Q30,39 35,37 Q43,36 47,31 Q48,40 37,42 L26,42 Z",light);
            if(Choice==4)
                Path(d,"M19,27 Q22,24 26,25 L24,31 Z M27,25 L32,25 L30,30 Z",shade);
            if(Choice==0)
                Path(d,"M24,27 L25,29.5 L28,30 L25.5,31.4 L25,34 L23.6,31.6 L21,31 L23,29.6 Z","#D6CBFF");
        }
        private void Head(DrawingContext d)
        {
            if(Choice==IslandMascot.LuoXiaoheiChoice)
            {
                Path(d,"M26,22 Q26,17 30,13 Q24,9 24,3.5 Q24,2 26,2.7 Q34,4 39,10 Q46,8 54,10 Q60,4 68,2.7 Q70,2 70,4.5 Q69,11 65,15 Q70,21 68,28 C66,35 58,38 47,38 C34,38 24,32 26,22 Z",coat,ink,0.9);
                Path(d,"M27,5.5 Q32,6.5 36,10.7 Q32,10.9 31,12 Q28,9.4 27,5.5 Z M58,10.7 Q62,6.6 67,5.5 Q66,9.6 63.5,12.5 Q61,11.2 58,10.7 Z","#3B3B3B");
                Path(d,"M45.5,32 Q47.2,31.2 49,32 L47.3,34 Z","#717171");
                return;
            }
            if(Choice==1)
            {
                Path(d,"M31,9 Q34,5 39,7 Q43,4 48,7 Q55,5 57,10 Q59,13 57,17 Q60,23 56,27 Q55,32 48,31 Q42,34 37,31 Q30,32 30,26 Q26,22 29,17 Q27,12 31,9 Z",coat,ink);
                Dot(d,33,12,2.4,2,shade); Dot(d,55,13,1.6,2,shade); Dot(d,34,25,1.7,1.2,shade);
                Path(d,"M40,25 Q44,30 50,25",null,ink);
                Dot(d,51,23.6,2.6,1.4,"#ED9677");
                return;
            }
            if(Choice==2)
            {
                Path(d,"M36,16 Q43,12 50,15 Q56,16 56,22 Q60,25 55,29 Q47,34 39,30 Q33,27 36,16 Z",light,ink);
                Path(d,"M39,17 Q36,18 32,25 Q28,29 26,24 Q25,18 33,15 Z",shade,ink);
                Path(d,"M34,17 C29,15 32,9 36,10 C36,5 42,5 45,7 C51,4 55,8 54,11 C59,14 54,18 51,17 Q47,21 43,17 Q37,21 34,17 Z",coat,ink);
            }
            else
            {
                bool wolf=Choice==3;
                Path(d,wolf ? "M32,19 L31,4 L40,11 Q44,9 48,12 L54,3 L55,18 L60,22 L56,24 L60,25 Q54,33 45,33 Q34,32 29,25 L33,25 L29,22 Z" :
                    "M31,21 L32,6 Q32,4 34,6 L40,12 Q45,10 48,12 L54,6 Q56,4 56,8 L55,19 Q61,26 55,30 Q48,36 37,31 Q30,30 30,24 Z",coat,ink,1.5);
                Path(d,"M34,9 L38,13 L34,15 Z M50,14 L54,9 L53,16 Z",Choice==0 ? "#B29AC1" : "#ECA5AB");
                Path(d,wolf ? "M34,22 L40,25 L43,21 Q47,27 52,22 L58,23 Q57,31 47,32 Q38,32 34,22 Z" :
                    "M39,26 Q41,23 45,25 Q49,22 53,24 Q57,23 57,26 Q54,32 46,32 Q40,31 39,26 Z",light);
                if(Choice==3)
                    Path(d,"M34,29 Q43,34 51,31 L46,37 L42,35 L38,39 L37,34 L33,33 Z","#69C8C9",ink);
                if(Choice==4) Path(d,"M38,13 Q41,11 44,12 L42,17 Z M45,12 L48,12 L47,16 Z",shade);
            }
            Path(d,"M48,24 Q51,23 53,24 L50.8,26.5 Q50,27 48,24 Z",ink);
            Path(d,"M50.5,26.2 Q49,29 47,27.8",null,ink,0.9);
            Dot(d,39,25,2.2,1.2,Choice==0 ? "#B48FA5" : "#ECA5A0");
        }
        private void Eyes(DrawingContext d)
        {
            if(Choice==IslandMascot.LuoXiaoheiChoice)
            {
                Dot(d,36.9,23,9.4,9.2,light); Dot(d,56.5,23,9.35,9.2,light);
                Dot(d,38.2,23.6,2.4,2.4,coat); Dot(d,57.8,23.6,2.4,2.4,coat);
                return;
            }
            string eyeColor=Choice==0 ? "#BEF4C4" : ink;
            Dot(d,42.5,20.5,2.0,2.8,eyeColor); Dot(d,53,20.3,1.65,2.35,eyeColor);
            string glint=Choice==0 ? ink : "#FFFFFF";
            Dot(d,43,19.6,0.7,0.85,glint); Dot(d,53.3,19.6,0.55,0.63,glint);
        }

        private void XiaoheiCompanion(DrawingContext d)
        {
            Path(d,"M1,43 Q1,38.5 5.5,38.5 Q10,38.5 10,43 Q10,47.5 5.5,47.5 Q1,47.5 1,43 Z",coat,ink,0.75);
            Dot(d,3.8,42.5,1.3,1.3,light); Dot(d,7.2,42.5,1.3,1.3,light);
        }
    }
}
