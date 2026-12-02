using AK.Core;
using AK.Entities;
using NUnit.Framework;
using Unity.Collections;

namespace AK.Tests.Entities
{
	public class UidKeyTests
	{
		[Test]
		public void From_ThenToUid_RoundTripsTheValue()
		{
			for (int i = 0; i < 32; i++)
			{
				Uid    uid = Uid.NewRandom();
				UidKey key = UidKey.From(uid);

				Assert.AreEqual(uid.Hi, key.Hi);
				Assert.AreEqual(uid.Lo, key.Lo);
				Assert.AreEqual(uid, key.ToUid());
				Assert.AreEqual(uid.ToString(), key.ToString());
			}
		}

		[Test]
		public void From_ParsedUid_ReadsItsText()
		{
			Uid    uid = Uid.Parse("0123456789abcdeffedcba9876543210");
			UidKey key = UidKey.From(uid);

			Assert.AreEqual(0x0123456789abcdefUL, key.Hi);
			Assert.AreEqual(0xfedcba9876543210UL, key.Lo);
		}

		[Test]
		public void GetHashCode_MatchesUid_ForTheSameValue()
		{
			Assert.AreEqual(Uid.None.GetHashCode(), UidKey.None.GetHashCode());

			for (int i = 0; i < 64; i++)
			{
				Uid uid = Uid.NewRandom();
				Assert.AreEqual(uid.GetHashCode(), UidKey.From(uid).GetHashCode());
			}

			Uid edge = Uid.FromParts(ulong.MaxValue, ulong.MaxValue);
			Assert.AreEqual(edge.GetHashCode(), new UidKey(ulong.MaxValue, ulong.MaxValue).GetHashCode());
		}

		[Test]
		public void None_IsTheZeroKey_AndMirrorsUidNone()
		{
			Assert.IsTrue(UidKey.None.IsNone);
			Assert.IsTrue(default(UidKey).IsNone);
			Assert.AreEqual(Uid.None, UidKey.None.ToUid());
			Assert.IsTrue(UidKey.From(Uid.None).IsNone);
			Assert.IsFalse(new UidKey(0, 1).IsNone);
			Assert.IsFalse(new UidKey(1, 0).IsNone);
		}

		[Test]
		public void Equality_ComparesBothHalves()
		{
			var a = new UidKey(1, 2);

			Assert.IsTrue(a == new UidKey(1, 2));
			Assert.IsTrue(a.Equals(new UidKey(1, 2)));
			Assert.IsTrue(a.Equals((object)new UidKey(1, 2)));
			Assert.IsTrue(a != new UidKey(1, 3));
			Assert.IsTrue(a != new UidKey(2, 2));
			Assert.IsFalse(a.Equals("not a key"));
		}

		[Test]
		public void Keys_WorkInANativeHashMap()
		{
			var map = new NativeHashMap<UidKey, int>(16, Allocator.Temp);
			try
			{
				Uid first  = Uid.NewRandom();
				Uid second = Uid.NewRandom();
				map.Add(UidKey.From(first), 1);
				map.Add(UidKey.From(second), 2);

				Assert.IsTrue(map.TryGetValue(UidKey.From(Uid.FromParts(first.Hi, first.Lo)), out int value));
				Assert.AreEqual(1, value);
				Assert.IsFalse(map.ContainsKey(UidKey.None));
			}
			finally
			{
				map.Dispose();
			}
		}
	}
}
