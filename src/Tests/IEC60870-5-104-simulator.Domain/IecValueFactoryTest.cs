using IEC60870_5_104_simulator.Domain;
using IEC60870_5_104_simulator.Domain.ValueTypes;

namespace IEC60870_5_104_simulator.Domain.UnitTests
{
    public class IecValueFactoryTest
    {
        [Theory]
        [InlineData(10.4, 10)]
        [InlineData(10.5, 10)]
        [InlineData(10.6, 11)]
        [InlineData(-10.6, -11)]
        public void FromNumber_RoundsStepPositions(double value, int expected)
        {
            var result = IecValueFactory.FromNumber(Iec104DataTypes.M_ST_NA_1, value);

            Assert.Equal(new IecIntValueObject(expected), result);
        }

        [Theory]
        [InlineData(10.9, 10)]
        [InlineData(-10.9, -10)]
        public void FromNumber_TruncatesScaledValues(double value, int expected)
        {
            var result = IecValueFactory.FromNumber(Iec104DataTypes.M_ME_NB_1, value);

            var scaled = Assert.IsType<IecValueScaledObject>(result);
            Assert.Equal(expected, scaled.Value.Value);
        }

        [Theory]
        [InlineData(Iec104DataTypes.M_ME_NC_1)]
        [InlineData(Iec104DataTypes.M_ME_NA_1)]
        public void FromNumber_KeepsFloatForFloatTypes(Iec104DataTypes type)
        {
            var result = IecValueFactory.FromNumber(type, 12.5);

            var flt = Assert.IsType<IecValueFloatObject>(result);
            Assert.Equal(12.5f, flt.Value);
        }

        [Fact]
        public void FromNumber_RejectsDiscreteTypes()
        {
            Assert.Throws<NotSupportedException>(
                () => IecValueFactory.FromNumber(Iec104DataTypes.M_SP_NA_1, 1));
        }
    }
}
