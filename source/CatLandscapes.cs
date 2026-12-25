using System;
using System.Drawing;
using System.Drawing.Drawing2D;

internal static partial class PixelTabby
{
    // Landscape coordinates are on a 65 x 34 pixel grid. The card clips the sky.
    private sealed class Canvas
    {
        internal readonly Graphics g;
        internal Canvas(Graphics surface) { g=surface; }
        internal void R(int color,int x,int y,int width=1,int height=1)
        {Block(g,color,x,y,width,height);}
        internal void Sky(int top,int bottom)
        {
            using(var b=new LinearGradientBrush(new Rectangle(0,0,65,34),C(top),C(bottom),90f))
                g.FillRectangle(b,0,0,65,34);
        }
        internal void Disc(int c,int x,int y,int r)
        {
            for(int v=-r;v<=r;v++)
            {
                int n=(int)Math.Sqrt((r+.35)*(r+.35)-v*v);
                R(c,x-n,y+v,2*n+1);
            }
        }
        internal void Line(int c,int x,int y,int u,int v)
        {
            int n=Math.Max(Math.Abs(x-u),Math.Abs(y-v));
            if(n==0){R(c,x,y);return;}
            for(int i=0;i<=n;i++)R(c,x+(int)Math.Round((u-x)*(double)i/n),y+(int)Math.Round((v-y)*(double)i/n));
        }
        internal void Star(int x,int y,int color)
        {R(color,x-1,y,3);R(color,x,y-1,1,3);R(0xfff6d6,x,y);}
        void Cloud(int x,int y,int c)
        {R(c,x,y,14,1);R(c,x+2,y-1,10);R(c,x+4,y-2,5);R(c,x+5,y-3,3);}
        void Pine(int x,int y,int height,int c)
        {
            R(c,x,y-height,1,height);
            for(int i=1;i<height-1;i++){int w=(i+(i%4))/4;R(c,x-w,y-height+i,2*w+1);}
        }
        void Ridge(int baseY,int height,int hue,int offset)
        {
            for(int x=0;x<65;x++)
            {int m=Math.Abs((x+offset)%28-14);int top=baseY-m*height/14;R(hue,x,top,1,35-top);}
        }
        void Stars(int seed)
        {
            for(int i=0;i<21;i++)R(i%2==1?0xa9b6ed:0xffeed2,(i*23+seed)%64,2+((i*7+i*i+seed)%18));
            Star(12,8,0xffdb9c);Star(57,13,0xd1b9fe);
        }
        void Ground(int y,int top,int shadow)
        {R(shadow,0,y,65,34-y);R(top,0,y,65,2);}
        void Waves(int y,int baseColor,int glint,int center)
        {
            R(baseColor,0,y,65,34-y);
            for(int i=0;i<22;i++)
                R(glint,(i*17+9)%65,y+1+i*5%(34-y),i%4+1);
            for(int i=0;i<5;i++)R(0xffedb7,center-4+i%2*3,y+1+i*2,8-i);
        }
        void Tree(int x,int y,int leaves,int light)
        {
            R(0x4e3846,x,y-15,3,17);
            Line(0x4e3846,x+1,y-8,x+8,y-15);Line(0x4e3846,x,y-6,x-9,y-14);
            Disc(leaves,x+1,y-19,7);Disc(leaves,x+8,y-16,5);Disc(leaves,x-6,y-16,6);
            Disc(light,x-2,y-21,6);Disc(light,x+6,y-19,5);Disc(light,x-7,y-19,5);
        }
        void Flower(int x,int y,int edge,int center)
        {R(edge,x-1,y,3);R(edge,x,y-1,1,3);R(center,x,y);}
        void Balloon(int x,int y,int c,int r)
        {
            Disc(c,x,y,r); R(c,x-2,y+r-1,5,2);R(0xffdeb0,x-1,y-r,2,2*r+1);
            R(0x604654,x-1,y+r+2,3,2);R(0x935952,x-1,y+r+1);R(0x935952,x+1,y+r+1);
        }
        void CampFire(int x,int y)
        {
            R(0x9c4f37,x-4,y,9,2);R(0xf48636,x-3,y-2,7,2);R(0xff873e,x-2,y-5,2,5);
            R(0xff7028,x+2,y-4,1,3);R(0xffc754,x-1,y-3,3,4); R(0xffef87,x,y-2,1,3);
            R(0xffb03a,x+2,y-7);R(0xffec76,x-1,y-9);
        }
        void Lantern(int x,int y)
        {
            R(0x331e34,x,y-4,1,4);R(0xf55439,x-2,y,5,6);R(0xff9d48,x-1,y,3,6);
            R(0xffdb83,x,y+1,1,4);R(0x572533,x-1,y-1,3);R(0x671f26,x-1,y+6,3);R(0xee723e,x,y+7,1,2);
        }
        internal void Scene(int n)
        {
            switch(n)
            {
                case 1: // cherry blossoms
                    Sky(0x8374bc,0xffcfae); Disc(0xffecce,44,11,6);Cloud(26,8,0xf6c7df);
                    Ridge(25,7,0x986693,3);Waves(22,0xcf91b3,0xf1a8bf,44);
                    Ground(29,0xa35478,0x543456);Tree(5,29,0xce527a,0xfd88ad);
                    for(int i=0;i<14;i++)R(0xffc4d3,(i*13+1)%25,i*9%13,2,1);
                    Back(g,19,13);for(int i=0;i<11;i++)R(0xffccce,11+i*19%53,2+i*11%29,2,1);
                    break;
                case 2: // lighthouse
                    Sky(0x56aad1,0xffdeb0);Cloud(-2,12,0xf9f7dd);Cloud(9,7,0xfff6dc);Cloud(48,6,0xe1f7fc);
                    Waves(19,0x287eab,0x66cdd2,30);R(0x374965,42,20,24,3);R(0x4b7763,46,18,19,3);
                    R(0xfff0df,50,8,6,11);R(0xd65440,50,11,6,3);R(0xd65440,49,17,8,2);
                    R(0x343650,49,7,8,2);R(0xfbc45a,51,5,4,2);R(0xd94b47,50,4,6);R(0xd94b47,52,3,2);
                    for(int i=0;i<3;i++){int x=23+7*i,y=6+(i==1?3:0);Line(0x375375,x,y,x+2,y+1);Line(0x375375,x+2,y+1,x+4,y);}
                    R(0x312d42,32,20,8,1);for(int i=0;i<5;i++)R(0xffffea,36-i,15+i,i+1);
                    Ground(29,0xc88752,0x754442);for(int i=3;i<65;i+=7)R(0x4d3741,i,29,1,5);Back(g,9,12);break;
                case 3: // rain over the river
                    Sky(0x283956,0x84a3bc);
                    for(int i=0;i<12;i++)
                    {
                        int t=7+(i*7)%11;R(i%2==0?0x405975:0x354560,i*6,t,7,24-t);
                        for(int j=0;j<5;j++)R(j%3==1?0xfacb83:0x7697ae,i*6+j%2*3+1,t+2+j/2*3,1,2);
                    }
                    Waves(22,0x2b405b,0x638897,50);
                    for(int i=0;i<43;i++){int x=(i*29)%67,y=(i*13+i*i)%26;Line(0x91bed2,x,y,x-1,y+2);}
                    Ground(30,0x90bcc5,0x28384e);Back(g,18,13);
                    R(0x422947,34,10,1,18);R(0xffdf6e,33,4,1,3);
                    for(int i=0;i<8;i++){int w=(int)Math.Sqrt(1.9*(64-(8-i)*(8-i)));R(0xf5aa32,33-w,6+i,2*w+1);}
                    R(0xffdc65,22,12,23,2);R(0xf1a540,31,13,4);R(0xffeb94,28,9,4);break;
                case 4: // mountain camp
                    Sky(0x111b3f,0xb96162);Stars(1);Ridge(25,14,0x484360,0);Ridge(30,13,0x25394d,21);
                    for(int i=0;i<6;i++)Pine(2+11*i,29,11+i*7%14,0x142f37);
                    Ground(27,0x445046,0x172c30);
                    for(int i=0;i<13;i++){R(0xc56031,48-i,15+i,i*2+2);R(0xffb54e,48-i/2,15+i,i+1);}
                    R(0xffe19a,47,24,4,3);Back(g,10,12); CampFire(34,28);break;
                case 5: // tiny hilltop castle
                    Sky(0x3e3b92,0xd4a6f6);Cloud(10,7,0xbcb3ef);Cloud(27,17,0xd4c9ff);Star(6,8,0xfbf7a7);Star(32,7,0xfde9a6);
                    for(int i=0;i<3;i++){int x=39+8*i,y=i==1?6:11;
                        R(0xe0cff0,x,y+3,7,19-y);R(0xa493cc,x+5,y+3,2,19-y);R(0x49417e,x+2,y+5,2,3);
                        for(int j=0;j<5;j++)R(0xc9497a,x+3-j,y-1+j,j*2+1);}
                    R(0xffdf91,50,1,1,5);R(0xff887b,51,1,4,2);R(0x665e90,34,22,31,3);R(0x7dcb8b,34,21,31,2);
                    for(int i=0;i<6;i++)R(0x544782,36+i*2,25+i,24-i*4);
                    R(0x745177,0,29,31,5);R(0x96d987,0,28,31,2);Back(g,8,11);
                    for(int i=0;i<3;i++){int x=26+5*i,y=21-2*i;R(0xffb535,x,y,3,4);R(0xffec87,x+1,y,1,3);}break;
                case 6: // coffee by the window
                    Sky(0x96586e,0xffbc75);Disc(0xffe5a7,41,12,8);
                    for(int i=0;i<11;i++){int y=16+i*5%7;R(0x87586c,i*6,y,6,15);R(0xffce7c,i*6+2,y+1,2,2);}
                    for(int i=7;i<65;i+=18)R(0x462e42,i,0,2,30);
                    R(0x462e42,0,5,65,2);Ground(28,0xc5815c,0x643744);Back(g,17,11);
                    R(0xffe7bd,43,21,9,7);R(0xfff4dd,52,22,3,1);R(0xfff4dd,54,23,1,3);R(0xffe7bd,52,26,3);
                    R(0x944426,44,21,7);Line(0xffedcf,46,18,48,16);Line(0xffedcf,48,16,46,14);
                    R(0xc26142,5,23,8,5);Disc(0x3f7f54,9,19,4);Disc(0x65a559,6,18,2);break;
                case 7: // snow cabin
                    Sky(0x28315d,0xa3bee9);Ridge(25,9,0x849dc4,13);Pine(7,29,22,0x294762);Pine(30,26,14,0x34476a);Pine(61,26,21,0x32496d);
                    R(0x9a4c41,38,15,18,12);R(0x5e3440,51,7,3,9);
                    for(int i=0;i<10;i++){R(0x583345,46-i,8+i,i*2+3);R(0xd7ebfa,45-i,8+i,3);R(0xd7ebfa,47+i,8+i,3);}
                    R(0xffdd7e,40,19,5,5);R(0x603038,42,19,1,5);R(0xffcf6d,49,19,4,8);
                    Ground(27,0xf4f4ff,0xb3d2ed);Back(g,10,11);
                    for(int i=0;i<52;i++)R(0xfffaff,(i*23+14)%65,(i*i+3*i+5)%29);break;
                case 8: // basketball court
                    Sky(0x96456b,0xffaf60);Disc(0xffdb83,24,13,6);
                    for(int i=0;i<15;i++){int y=17+i*7%6;R(0x553e66,i*5,y,5,26-y);}
                    Ground(26,0xb56354,0x76414d);R(0xffdb9e,0,31,65,1);R(0x2c2a45,55,9,2,18);
                    R(0xeee0c5,48,5,15,10);R(0x794854,49,6,13,8);R(0xf4e6e0,51,9,6,5);R(0x99405a,52,10,4,3);
                    R(0xff6941,46,14,10,2);Line(0xffebb8,47,16,50,20);Line(0xffebb8,54,16,52,20);R(0xffdfb0,50,20,3);
                    Disc(0x5c2d3a,36,6,4);Disc(0xff893c,36,6,3);R(0x702c2d,33,6,7);R(0x702c2d,36,3,1,7);
                    Back(g,8,12);R(0x3a7be2,12,22,6,5);R(0xffffff,15,23,1,3);break;
                case 9: // ringed planet
                    Sky(0x151934,0x53447c);Stars(9);Disc(0xff9c66,44,13,9);R(0xffd389,36,9,17,2);R(0xe36c66,36,16,16,2);
                    Line(0xb79afb,29,20,60,8);Line(0xe4bfff,28,21,60,9);Line(0xffdfb6,32,20,57,11);
                    Disc(0x8edbe1,19,6,3);Ridge(37,10,0x70628b,8);Ground(29,0x9292b7,0x565674);Back(g,9,12);break;
                case 10: // a reading nook
                    Sky(0x78bfc1,0xffe7a8);Tree(32,30,0x518575,0x9aba71);Cloud(20,5,0xfff0c6);
                    for(int i=0;i<2;i++){
                        int x=i==0?0:46;R(0x422f3b,x,0,19,31);
                        int[] books={0xbc4c4c,0xb69768,0x438181,0x6f6f9b,0xf0b556};
                        for(int j=0;j<3;j++){R(0x945c46,x,j*10+8,19,2);for(int k=0;k<5;k++){
                            int h=5+(k+j)%3;R(books[(k+j+i)%5],x+k*3+2,j*10+8-h,2,h);R(0xfcd694,x+k*3+2,j*10+6,2);}}}
                    Ground(28,0xc88657,0x663938);Back(g,24,11);R(0x417487,42,25,12,3);R(0xffe1ba,43,26,11);
                    R(0xcb4e42,40,22,11,3);R(0xffefd6,41,23,10);break;
                case 11: // lantern alley
                    Sky(0x352244,0xde6055);Disc(0xffd592,31,8,5);
                    for(int i=0;i<4;i++){int x=i*9,y=6+i*4; R(0x5f2b43,x,y,8,28-y);R(0x472740,57-x,y,8,28-y);
                        R(0xe36c3b,x+2,y+5,4,6);R(0xffaf5a,58-x,y+4,4,7);R(0x20233b,x-1,y,11,3);R(0x20233b,55-x,y,11,3);}
                    Ground(27,0xbc6549,0x703454);Lantern(9,7);Lantern(19,12);Lantern(45,12);Lantern(55,7);
                    Back(g,25,13);R(0xbb3440,29,21,7,2);break;
                case 12: // aurora
                    Sky(0x0b214a,0x684dba);Stars(13);
                    for(int i=0;i<65;i++){
                        int y=8+(int)(4*Math.Sin(i*.15)+3*Math.Cos(i*.21));
                        R(0x27577d,i,y,1,6);R(0x388ea1,i,y+3,1,3);R(0x63e5c9,i,y+6);R(0xbd8ee2,i,y+7);}
                    Ridge(26,10,0x384276,3);Ridge(29,8,0x24345c,16);Pine(61,29,19,0x0d273b);Pine(6,30,15,0x152845);
                    Ground(29,0x6484b3,0x2a3665);Back(g,22,12);
                    Sprite(g,40,15,1,"..bbbb","..b..b","..b..b","bbb.bb","bb..bb");break;
                case 13: // balloon flight
                    Sky(0x698acd,0xffb093);Cloud(-2,11,0xfbc5cb);Cloud(24,6,0xffd9c4);Cloud(47,22,0xffdfc0);
                    Balloon(44,12,0xe4585c,7);Balloon(13,7,0x3ebaba,4);Balloon(59,7,0xff8260,3);
                    for(int i=0;i<9;i++)Disc(0xffead5,i*9,31+i%3,6);
                    Back(g,17,12);R(0xa3513f,8,27,36,8);R(0xffc06d,6,26,40,2);
                    for(int i=8;i<44;i+=4)R(0xda8c49,i,29,2,6);break;
                case 14: // windmill and sunflowers
                    Sky(0x4ba8c2,0xffeba6);Cloud(4,8,0xfff5df);Cloud(23,12,0xfff5df);
                    Disc(0xffde83,57,7,4);Ridge(28,8,0x689a54,2);Ground(25,0xaca448,0x698044);
                    R(0xffdeb0,42,15,8,10);R(0x824637,44,20,3,5);Disc(0xbb5434,46,14,5);R(0xffdeb0,41,15,11,3);
                    for(int i=-1;i<=1;i+=2)for(int k=-1;k<=1;k+=2){
                        Line(0x88482f,46,14,46+8*i,14+8*k);Line(0xffffff,46+3*i,14+2*k,46+8*i,14+7*k);}
                    Disc(0xffe797,46,14,1);Back(g,15,11);
                    for(int i=0;i<12;i++){int x=i*6,y=26+i*3%6;R(0x30704e,x,y,1,8);Disc(0xfbb72f,x,y,2);Disc(0x8d4a31,x,y,1);}break;
                case 15: // lily pond
                    Sky(0x449881,0xb5dd8b);Tree(58,25,0x236255,0x39885a);Tree(2,23,0x266653,0x3c7c49);
                    Waves(13,0x278886,0x65c8aa,14);
                    for(int i=0;i<7;i++){int x=(i*23+5)%62,y=16+i*7%17;R(0x186f55,x-4,y,10,2);R(0x83b446,x-3,y-1,8,2);Flower(x,y-2,0xf6a4bd,0xffedc4);}
                    R(0x125641,16,28,30,3);R(0x7dbb49,15,27,31,2);Back(g,22,10);R(0x205833,20,6,16,2);R(0x89c251,21,5,14,2);
                    R(0xb1dd72,24,4,7,2);R(0x35783b,27,7,1,5);break;
            }
        }
    }
}
