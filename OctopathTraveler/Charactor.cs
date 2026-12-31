using System;


namespace OctopathTraveler
{
	class Charactor : IGVASRenameKey
	{
		private GVAS mGVAS;
		public Charactor(uint address)
		{
			mGVAS = new GVAS(this);

			for (int i = 0; i < 9; i++)
			{
				address = mGVAS.AppendValue(address);
			}

			address = SaveData.Instance().FindAddress("Sword_", address)[0];
			for (int i = 0; i < 11; i++)
			{
				address = mGVAS.AppendValue(address);
			}

			address = SaveData.Instance().FindAddress("HP_", address)[0];
			for (int i = 0; i < 12; i++)
			{
				address = mGVAS.AppendValue(address);
			}
		}

		public uint ID
		{
			get
			{
				GVASData data = mGVAS.Key("CharacterID");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Lv
		{
			get
			{
				GVASData data = mGVAS.Key("Level");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Exp
		{
			get
			{
				GVASData data = mGVAS.Key("Exp");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint RawHP
		{
			get
			{
				GVASData data = mGVAS.Key("RawHP");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint RawMP
		{
			get
			{
				GVASData data = mGVAS.Key("RawMP");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint FirstJob
		{
			get
			{
				GVASData data = mGVAS.Key("FirstJobID");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
            }
        }

		public uint SecondJob
		{
			get
			{
				GVASData data = mGVAS.Key("SecondJobID");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint JobPoint
		{
			get
			{
				GVASData data = mGVAS.Key("JobPoint");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint HP
		{
			get
			{
				GVASData data = mGVAS.Key("HP");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint MP
		{
			get
			{
				GVASData data = mGVAS.Key("MP");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint BP
		{
			get
			{
				GVASData data = mGVAS.Key("BP");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint SP
		{
			get
			{
				GVASData data = mGVAS.Key("SP");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint ATK
		{
			get
			{
				GVASData data = mGVAS.Key("ATK");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint DEF
		{
			get
			{
				GVASData data = mGVAS.Key("DEF");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint MATK
		{
			get
			{
				GVASData data = mGVAS.Key("MATK");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint MDEF
		{
			get
			{
				GVASData data = mGVAS.Key("MDEF");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint ACC
		{
			get
			{
				GVASData data = mGVAS.Key("ACC");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint EVA
		{
			get
			{
				GVASData data = mGVAS.Key("EVA");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint CON
		{
			get
			{
				GVASData data = mGVAS.Key("CON");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint AGI
		{
			get
			{
				GVASData data = mGVAS.Key("AGI");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
        }

		public uint Sword
		{
			get
			{
				GVASData data = mGVAS.Key("Sword");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Lance
		{
			get
			{
				GVASData data = mGVAS.Key("Lance");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Dagger
		{
			get
			{
				GVASData data = mGVAS.Key("Dagger");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Axe
		{
			get
			{
				GVASData data = mGVAS.Key("Axe");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Bow
		{
			get
			{
				GVASData data = mGVAS.Key("Bow");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Rod
		{
			get
			{
				GVASData data = mGVAS.Key("Rod");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Shield
		{
			get
			{
				GVASData data = mGVAS.Key("Shield");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Head
		{
			get
			{
				GVASData data = mGVAS.Key("Head");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Body
		{
			get
			{
				GVASData data = mGVAS.Key("Body");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Accessory1
		{
			get
			{
				GVASData data = mGVAS.Key("Accessory1");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public uint Accessory2
		{
			get
			{
				GVASData data = mGVAS.Key("Accessory2");
				return SaveData.Instance().ReadNumber(data.Address, data.Size);
			}
		}

		public string Rename(string key)
		{
			if (key == "Accessory")
			{
				String option = "1";
				if (mGVAS.HasKey("Accessory1")) option = "2";
				key += option;
			}
			return key;
		}
	}
}
