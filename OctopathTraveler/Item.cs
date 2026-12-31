
namespace OctopathTraveler
{
    class Item
	{
		private GVAS mGVAS;
		public Item(uint address)
		{
			mGVAS = new GVAS(null);

			for (int i = 0; i < 2; i++)
			{
				address = mGVAS.AppendValue(address);
			}
		}

		public uint ID
		{
			get
			{
				GVASData data = mGVAS.Key("ItemID");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

        public uint Count
		{
			get
			{
				GVASData data = mGVAS.Key("Num");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}
	}
}
