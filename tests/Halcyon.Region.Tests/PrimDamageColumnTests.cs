using System;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The mapping between a prim's damage, damage type and health (handoff brief 123 item B6 stage 1) and the <c>prims.Damage</c>, <c>DamageType</c> and <c>Health</c> columns of region upgrade 8, as
    /// far as it can be tested without MySQL: the three are last in the insert's column list, its values block and its update list, a value of 0 is NULL, and a NULL, an absent value, a value of another
    /// type or one that is not a finite number is 0. The real store and load are <c>PrimDamageStoreTests</c> (integration).
    /// </summary>
    [TestFixture]
    public class PrimDamageColumnTests
    {
        private static SceneObjectPart Part()
        {
            return new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "p" };
        }

        [Test]
        public void TheColumnsAreLastInTheInsertTheValuesBlockAndTheUpdateList()
        {
            string columns = MySQLDataStore.PrimInsertPrefix.Substring(MySQLDataStore.PrimInsertPrefix.IndexOf('(') + 1);
            columns = columns.Substring(0, columns.IndexOf(')'));
            string[] names = columns.Split(',').Select(c => c.Trim()).ToArray();
            string block = MySQLDataStore.PrimValuesBlock(3).ToString();

            Assert.That(names.TakeLast(3), Is.EqualTo(new[] { "Damage", "DamageType", "Health" }));
            Assert.That(block.Count(c => c == '?'), Is.EqualTo(names.Length), "one placeholder for each column");
            Assert.That(block.TrimEnd(), Does.EndWith("?StartString3, ?Damage3, ?DamageType3, ?Health3)"), "numbered like the others, last");
            Assert.That(MySQLDataStore.PrimUpsertSuffix, Does.EndWith("Damage=VALUES(Damage), DamageType=VALUES(DamageType), Health=VALUES(Health)"));
            Assert.That(names.Distinct().Count(), Is.EqualTo(names.Length));
        }

        [Test]
        public void AValueOfZeroIsNullAndAnyOtherIsItsNumber()
        {
            SceneObjectPart prim = Part();
            Assert.That(PrimDamageColumns.DamageValueFor(prim), Is.Null);
            Assert.That(PrimDamageColumns.DamageTypeValueFor(prim), Is.Null);
            Assert.That(PrimDamageColumns.HealthValueFor(prim), Is.Null);

            prim.Damage = -12.5f; prim.DamageType = -1; prim.Health = 300f;
            Assert.That(PrimDamageColumns.DamageValueFor(prim), Is.EqualTo(-12.5).And.TypeOf<double>());
            Assert.That(PrimDamageColumns.DamageTypeValueFor(prim), Is.EqualTo(-1).And.TypeOf<int>());
            Assert.That(PrimDamageColumns.HealthValueFor(prim), Is.EqualTo(300.0).And.TypeOf<double>());
        }

        [Test]
        public void AnAbsentOrOddValueIsZeroAndAnAmountIsCutAtTheLimit()
        {
            SceneObjectPart prim = Part();
            prim.Damage = 5f; prim.DamageType = 5; prim.Health = 5f;

            PrimDamageColumns.Restore(prim, DBNull.Value, null, DBNull.Value);
            Assert.That((prim.Damage, prim.DamageType, prim.Health), Is.EqualTo((0f, 0, 0f)), "NULL is 0");

            PrimDamageColumns.Restore(prim, 40.25, 7, 12.5);
            Assert.That((prim.Damage, prim.DamageType, prim.Health), Is.EqualTo((40.25f, 7, 12.5f)));

            PrimDamageColumns.Restore(prim, 5000.0, int.MinValue, 1.0e30);
            Assert.That((prim.Damage, prim.DamageType, prim.Health), Is.EqualTo((100f, int.MinValue, 1.0e30f)), "the amount is cut, the others are as stored");

            PrimDamageColumns.Restore(prim, double.NaN, "x", double.PositiveInfinity);
            Assert.That((prim.Damage, prim.DamageType, prim.Health), Is.EqualTo((0f, 0, 0f)), "not finite, or not a number, is 0");

            PrimDamageColumns.Restore(prim, 1.0e300, 3000000000L, new byte[] { 1 });
            Assert.That((prim.Damage, prim.DamageType, prim.Health), Is.EqualTo((0f, 0, 0f)), "a value out of the range of its type, or of another type, is 0");
        }
    }
}
