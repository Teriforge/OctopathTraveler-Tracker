using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OctopathTraveler
{
	class TameMonster
	{
		private GVAS mGVAS;
		public TameMonster(uint address)
		{
			mGVAS = new GVAS(null);
			for (int i = 0; i < 3; i++)
			{
				address = mGVAS.AppendValue(address);
			}
		}

		public uint ID
		{
			get
			{
				GVASData data = mGVAS.Key("EnemyID");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Count
		{
			get
			{
				GVASData data = mGVAS.Key("Count");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public bool Used
		{
			get
			{
				GVASData data = mGVAS.Key("Used");
				return SaveData.Instance().ReadNumber(data.Address, data.Size) == 5U;
			}
		}
	}
}
