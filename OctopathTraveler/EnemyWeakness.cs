using System;

namespace OctopathTraveler
{
    class EnemyWeakness
    {
        private readonly uint mWeaponAddress;
        private readonly uint mMagicAddress;

        public int Num { get; }

        public EnemyInfo Info { get; }

        public EnemyWeakness(uint address, int num, EnemyInfo enermyInfo)
        {
            var gvas = new GVAS(null);
            gvas.AppendValue(SaveData.Instance().FindAddress("WeaknessOpen_", address)[0]);
            mWeaponAddress = gvas.Key("WeaknessOpen").Address;
            mMagicAddress = mWeaponAddress + 1;

            Num = num;
            Info = enermyInfo ?? throw new ArgumentNullException(nameof(enermyInfo));
        }

        public int RevealedCount
        {
            get
            {
                uint weapon = SaveData.Instance().ReadNumber(mWeaponAddress, 1) & Info.WeaponWeak;
                uint magic = SaveData.Instance().ReadNumber(mMagicAddress, 1) & Info.MagicWeak;
                return EnemyInfo.BitCount(weapon) + EnemyInfo.BitCount(magic);
            }
        }

        public string RevealedProgress => $"{RevealedCount}/{Info.WeakCount}";

        public bool IsBreakAll
        {
            get
            {
                bool isBreakWeapon = SaveData.Instance().ReadNumber(mWeaponAddress, 1) == Info.WeaponWeak;
                return isBreakWeapon && SaveData.Instance().ReadNumber(mMagicAddress, 1) == Info.MagicWeak;
            }
        }

        public bool Sword
        {
            get { return SaveData.Instance().ReadBit(mWeaponAddress, 0); }
        }

        public bool Lance
        {
            get { return SaveData.Instance().ReadBit(mWeaponAddress, 1); }
        }

        public bool Dagger
        {
            get { return SaveData.Instance().ReadBit(mWeaponAddress, 2); }
        }

        public bool Axe
        {
            get { return SaveData.Instance().ReadBit(mWeaponAddress, 3); }
        }

        public bool Bow
        {
            get { return SaveData.Instance().ReadBit(mWeaponAddress, 4); }
        }

        public bool Rod
        {
            get { return SaveData.Instance().ReadBit(mWeaponAddress, 5); }
        }

        public bool Fire
        {
            get { return SaveData.Instance().ReadBit(mMagicAddress, 0); }
        }

        public bool Ice
        {
            get { return SaveData.Instance().ReadBit(mMagicAddress, 1); }
        }

        public bool Thunder
        {
            get { return SaveData.Instance().ReadBit(mMagicAddress, 2); }
        }

        public bool Wind
        {
            get { return SaveData.Instance().ReadBit(mMagicAddress, 3); }
        }

        public bool Light
        {
            get { return SaveData.Instance().ReadBit(mMagicAddress, 4); }
        }

        public bool Dark
        {
            get { return SaveData.Instance().ReadBit(mMagicAddress, 5); }
        }
    }
}
