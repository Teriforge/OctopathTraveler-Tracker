using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OctopathTraveler
{
	class Mission
	{
		private readonly GVASData mState;
		private readonly GVASData mClear;

		public Mission(GVASData state, GVASData clear)
		{
			mState = state;
			mClear = clear;
		}


		public uint State
		{
			get{ return SaveData.Instance().ReadNumber(mState.Address, mState.Size); }
		}

		/// <summary>Solution used to complete the side story (1 or 2), 0 if not completed.</summary>
		public uint ClearIndex => SaveData.Instance().ReadNumber(mClear.Address, mClear.Size);
	}
}
