using Digibo.Model;
using DigitoyEngine;

// PORT: digiplay-net/Digibo.Module/MEModule.cs (Group2D + IBindingContext, "ME" etiketiyle GlobalModel.ME.Clone()
// dispatch ederdi). Yeni motor: modul = BindingContext; alt agactaki "<alan>@bind: Money" baglari buradaki TIPLI
// property'leri okur (sozluk anahtari degil; sozluk GlobalModel'in ic isi). Pull oldugu icin Clone/dispatch yok:
// ME degisince gorunum sonraki frame'de guncellenir.
namespace Digibo.Module
{
    [AddComponentMenu("Digibo/ME Module")]
    public sealed class MEModule : BindingContext
    {
        public string Nick => GlobalModel.myNick;
        public long Money => GlobalModel.myMoney;
        public int XP => GlobalModel.myXP;
        public long LevelPercent => GlobalModel.levelPercent;
        public int Level => GlobalModel.myLevelId;
        public int TotemId => GlobalModel.myTotemId;
        public int FaceId => GlobalModel.ME.ContainsKey("faceId") ? GlobalModel.ME.ToInt("faceId") : 0;
        public string Country => GlobalModel.myCountry;
    }
}
