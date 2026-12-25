using System;
using System.Drawing;
using System.Drawing.Drawing2D;

internal static partial class PixelTabby
{
    static readonly int[] Accents={0xffca80,0xffa7c6,0x93dafe,0xf9d260,0xffae70,0xa797f7,0xedb784,0x98e3ef,
        0xffae68,0xcaa1ff,0x8dd4b6,0xff9b83,0x88e2f9,0x9dc8ff,0xffd776,0xabe17f};
    static void Flower(Canvas c,int x,int y,int shade)
    {
        c.Disc(shade,x-2,y,1);c.Disc(shade,x+2,y,1);c.Disc(shade,x,y-2,1);c.Disc(shade,x,y+2,1);
        c.Disc(0xffe294,x,y,1);
    }
    static void Heart(Canvas c,int x,int y,int shade)
    {c.R(shade,x+1,y);c.R(shade,x+3,y);c.R(shade,x,y+1,5);c.R(shade,x+1,y+2,3);c.R(shade,x+2,y+3);}
    static void Portrait(Canvas c,int n,bool large,bool wink)
    {
        var g=c.g;
        int tone=Accents[n];
        c.R(0x374358,6,29,20,1);c.R(0x41516a,8,28,16);
        if(n==9){c.Disc(0x9ddafc,16,16,12);c.Disc(0x46598a,16,16,11);}
        if(n==3)
        {
            c.R(0xffd484,25,10,1,17);
            for(int i=0;i<7;i++){int w=2+(int)Math.Sqrt(133-3*(6-i)*(6-i));c.R(0xf4a82c,16-w,3+i,w*2+1);c.R(0xffdc6a,16-w/2,3+i,w+1);}
            c.R(0xffd657,16,2);
        }
        Body(g);
        c.R(0xf2a342,8,26,16,2);
        c.R(0xffe3bc,12,25,8,3);
        if(wink)
        {
            c.R(0xf6a545,10,17,4,2);c.R(0x583334,10,18,4);
            c.R(0xf6a545,19,17,4,2);c.R(0x583334,19,18,4);
        }
        switch(n)
        {
            case 1:
                Flower(c,21,12,0xff8bac);Flower(c,9,11,0xf5c6db);
                c.Line(0x59a963,14,28,19,22);c.R(0x90cf85,11,24,3,2);Flower(c,18,24,0xee739f);
                c.R(0xfda8c5,4,20,2);c.R(0xfdc8d8,25,13,2);break;
            case 2:
                c.R(0xd7e6ea,9,9,14,4);c.R(0x4277be,8,12,16,2);c.R(0xf9f7ed,11,8,10);
                c.R(0xffbd40,15,9,2,3);
                Sprite(g,8,22,1,"..............","...bbbbbbb..bb","..ba1bbbbbbbb.","..bbbbbbbbbbbb","...8999999..bb");
                break;
            case 3:
                c.R(0xfba332,9,23,15,5);c.R(0xffdf6d,11,23,11,2);c.R(0xffe767,15,26,2);c.R(0xffe767,15,28,2);
                c.R(0x7be1ff,3,11,1,3);c.R(0x7be1ff,6,20,1,2);c.R(0x7be1ff,28,17,1,4);break;
            case 4:
                c.R(0xc15139,9,22,14,2);c.R(0xef6543,13,23,3,5);
                c.Line(0xc6986a,18,27,29,15);c.R(0xfffbec,26,14,4,5);c.R(0xe6b793,26,18,4);c.R(0xffedc4,25,15,1,3);
                c.R(0xf76939,4,24,4,5);c.R(0xe54224,4,22,1,4);c.R(0xffb642,6,22,2,6);c.R(0xffea83,5,26,2,3);break;
            case 5:
                Sprite(g,7,22,1,"..11111111111111..",".1889999999999881.","189a1aa9999a6aa981","189111a888aba6a981",
                    "189a1aaaaaaaaba981","188881111111188881","18881........18881",".111..........111.");
                c.R(0xc4a7ff,7,11,18);c.R(0x8b6dd3,8,12,16);break;
            case 6:
                c.R(0xd99367,10,22,10,7);c.R(0xffefd9,10,22,10,5);c.R(0x9c4f31,11,22,8,1);
                c.R(0xffdeab,20,23,3);c.R(0xffdeab,22,23,1,4);c.R(0xffdeab,20,26,2);
                c.R(0xc47148,12,24,5,2);c.Line(0xd2c5be,25,21,27,19);c.Line(0xd2c5be,27,19,25,17);
                Heart(c,12,5,0xff8c87);break;
            case 7:
                c.R(0xb34756,11,8,11,2);c.R(0xb34756,13,6,7,2);
                c.R(0xd8585e,9,10,15,4);c.R(0xfff5e1,8,13,17,2);c.Disc(0xfff9de,16,4,2);
                for(int j=0;j<3;j++)c.R(0xffc6b8,11+5*j,10,2,2);
                c.R(0xbc4456,8,22,17,3);c.R(0xf2666d,11,23,3,7);c.R(0xfbe4c6,11,27,3);c.R(0xfbe4c6,19,22,2,3);break;
            case 8:
                c.R(0x2f79c5,9,23,14,5);c.R(0xe4f2fd,11,24,1,3);c.R(0xf2f6fe,13,23,1,4);
                c.R(0x386fb4,8,12,17,2);c.R(0xefffff,15,12,2,2);
                c.Disc(0x5a2d1b,21,25,5);c.Disc(0xf88335,21,25,4);
                c.R(0x652b21,21,21,1,9);c.R(0x652b21,17,25,9);c.Line(0x954021,18,22,19,24);c.Line(0x954021,24,22,23,24);break;
            case 9:
                c.R(0xf3f2ff,8,22,16,5);c.R(0xa1c7ed,10,27,12,2);c.R(0x5964a7,13,23,6,4);
                c.R(0x8debe1,14,24,2,1);c.R(0xff848d,17,24,1,1);c.R(0xf5faff,8,8,3);c.R(0xf5faff,7,9,1,3);
                c.R(0xe3ecff,3,14,3,6);c.R(0xe3ecff,26,14,3,6);break;
            case 10:
                Sprite(g,8,16,1,".11111....11111.","1.....1111.....1","1.....1..1.....1","1.....1..1.....1",".11111....11111.");
                Sprite(g,7,22,1,".55555......55555.",".5555555..5555555.","b5555555bb5555555b","b5999555bb5599955b","b5555555bb5555555b","b5555555bb5555555b","bbbbbbbbbbbbbbbbbb");break;
            case 11:
                c.Disc(0xf5f1e9,11,9,3);c.Disc(0xfffbf1,16,7,4);c.Disc(0xfffbef,21,9,3);
                c.R(0xf3ede2,10,9,13,5);c.R(0xcabfb6,10,13,13);
                c.R(0xffedcf,8,23,16,2);c.R(0xf45940,9,25,14,2);c.R(0xca3725,11,27,10,2);
                c.R(0xe99e41,10,23,12);c.R(0x56ae6c,12,22,3,2);c.Disc(0xffecb1,18,23,2);c.R(0xe99426,18,23);
                c.Line(0xd19b73,20,23,28,17);c.Line(0xffcea2,22,23,29,19);break;
            case 12:
                c.R(0x99e3fa,9,7,14,2);c.R(0x788fcc,7,9,3,7);c.R(0x788fcc,22,9,3,7);
                c.R(0x5a65bd,5,15,5,6);c.R(0xacb2ff,5,16,3,4);c.R(0x5a65bd,22,15,5,6);c.R(0xacb2ff,24,16,3,4);
                Sprite(g,25,5,1,"..bbbb","..b..b","..b..b","bbb.bb","bb..bb");
                c.R(0xb87cff,11,23,10,2);break;
            case 13:
                c.R(0x825142,8,11,17,3);c.R(0x9c6750,10,9,13,2);
                c.Disc(0xffdc88,12,11,3);c.Disc(0x4f8bb3,12,11,2);c.R(0xc9f5ff,11,10,2);
                c.Disc(0xffdc88,20,11,3);c.Disc(0x4f8bb3,20,11,2);c.R(0xc9f5ff,19,10,2);
                c.R(0xd55745,9,23,16,2);c.Line(0xff724b,23,23,29,21);c.Line(0xd34041,23,24,31,23);break;
            case 14:
                c.R(0xe1a03d,10,8,12,5);c.R(0xffce68,11,7,10,4);c.R(0xc3693c,10,11,12);
                c.R(0xffdc79,6,12,20,2);
                c.R(0x5f9d53,20,22,2,6);c.R(0x80bb50,21,25,4,2);c.Disc(0xffce39,21,22,4);c.Disc(0x7b4729,21,22,2);break;
            case 15:
                c.R(0x74b650,11,7,11,4);c.R(0x83d666,8,11,17,3);c.R(0xc6ed82,9,14,15);
                for(int j=11;j<=21;j+=10){c.Disc(0x7ab852,j,8,3);c.Disc(0xfff7dc,j,8,2);c.R(0x202c2e,j,7,1,2);}
                c.R(0x75b94b,9,23,14,4);c.R(0xc4df77,13,24,6,4);Flower(c,23,25,0xfdaec4);break;
        }
        if(n!=3 && n!=5 && n!=8 && n!=11)
        {
            c.R(0xfce6be,8,25,3,3);c.R(0xfce6be,21,25,3,3);
        }
        c.Star(4,7,tone);
        if(n!=12)c.Star(28,9,tone);
        if(large)
        {
            c.Star(-4,18,0x91abc4); c.Star(36,22,tone);
            if(n!=6 && n!=7 && n!=9 && n!=11 && n!=15)Heart(c,15,2,tone);
        }
    }
}
