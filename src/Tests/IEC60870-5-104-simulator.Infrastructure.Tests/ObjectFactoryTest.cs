using IEC60870_5_104_simulator.Domain;
using IEC60870_5_104_simulator.Domain.Service;
using IEC60870_5_104_simulator.Domain.ValueTypes;
using IEC60870_5_104_simulator.Infrastructure.Interfaces;
using lib60870.CS101;
using Moq;

namespace IEC60870_5_104_simulator.Infrastructure.Tests
{
    public class ObjectFactoryTest
    {
        private static readonly IecAddress Address = new(123, 89);

        private readonly ObjectFactory factory;
        private readonly Mock<IInformationObjectTemplate> templateMock;
        private readonly DatapointRegistry registry;

        public ObjectFactoryTest()
        {
            templateMock = new Mock<IInformationObjectTemplate>();
            registry = new DatapointRegistry();
            factory = new ObjectFactory(templateMock.Object, registry);
        }

        /// <summary>Registers a datapoint and gives it a concrete stored value, as a real cycle would.</summary>
        private Iec104DataPoint Register(Iec104DataTypes type, SimulationMode mode = SimulationMode.Static, double seed = 10)
        {
            var datapoint = new Iec104DataPoint(Address, type) { Mode = mode };
            datapoint.Value = SeedValue(type);
            registry.Add(datapoint);
            return datapoint;
        }

        private static IecValueObject SeedValue(Iec104DataTypes type)
        {
            if (type.IsSinglePoint()) return new IecSinglePointValueObject(true);
            if (type.IsDoublePoint()) return new IecDoublePointValueObject(IecDoublePointValue.ON);
            return IecValueFactory.FromNumber(type, 10);
        }

        [Fact]
        public void GetInformationObjectTest_GetStepposition_Verify()
        {
            Iec104DataTypes testType = Iec104DataTypes.M_ST_NA_1;
            factory.CreateRandomInformationObject(Register(testType));

            templateMock.Verify(v => v.GetStepposition(89, It.IsAny<IecValueObject>(), testType));
        }

        [Fact]
        public void GetInformationObjectTest_GetDoublePoint_Verify()
        {
            Iec104DataTypes testType = Iec104DataTypes.M_DP_TA_1;
            factory.CreateRandomInformationObject(Register(testType));

            templateMock.Verify(v => v.GetDoublePoint(89, It.IsAny<IecDoublePointValueObject>(), testType));
        }

        [Theory]
        [InlineData(Iec104DataTypes.M_ST_NA_1)]
        [InlineData(Iec104DataTypes.M_ME_NB_1)]
        [InlineData(Iec104DataTypes.M_ME_NC_1)]
        [InlineData(Iec104DataTypes.M_ME_NA_1)]
        public void CreateRandomInformationObject_WrapsTheStrategyResultForAnalogTypes(Iec104DataTypes type)
        {
            var dp = Register(type, SimulationMode.RandomWalk);
            dp.FluctuationRate = 0;

            factory.CreateRandomInformationObject(dp);

            Assert.Equal(10, Numeric(registry.Get(Address).Value));
        }

        [Fact]
        public void CreateRandomInformationObject_RandomWalkMovesTheStoredValue()
        {
            var dp = Register(Iec104DataTypes.M_ME_NC_1, SimulationMode.RandomWalk);
            dp.FluctuationRate = 5;

            factory.CreateRandomInformationObject(dp);

            double moved = Numeric(registry.Get(Address).Value);
            Assert.InRange(moved, 5, 15);
        }

        [Fact]
        public void CreateRandomInformationObject_ClampsAnalogToConfiguredBounds()
        {
            var dp = Register(Iec104DataTypes.M_ME_NC_1, SimulationMode.GaussianNoise);
            dp.BaseValue = 10_000;
            dp.MinValue = 50;
            dp.MaxValue = 60;
            dp.FluctuationRate = 0;

            factory.CreateRandomInformationObject(dp);

            Assert.Equal(60, Numeric(registry.Get(Address).Value));
        }

        [Fact]
        public void CreateRandomInformationObject_ClampsStepPositionsToIecRangeWithoutConfiguredBounds()
        {
            var dp = Register(Iec104DataTypes.M_ST_NA_1, SimulationMode.RandomWalk);
            registry.SetValue(Address, new IecIntValueObject(StepPositionConst.STEP_POSITION_MAX));
            dp.FluctuationRate = 4;

            factory.CreateRandomInformationObject(dp);

            Assert.Equal(StepPositionConst.STEP_POSITION_MAX, Numeric(registry.Get(Address).Value));
        }

        [Fact]
        public void CreateRandomInformationObject_RandomWalkOnSinglePointTogglesInsteadOfComputing()
        {
            var dp = Register(Iec104DataTypes.M_SP_NA_1, SimulationMode.RandomWalk);

            factory.CreateRandomInformationObject(dp);

            Assert.IsType<IecSinglePointValueObject>(registry.Get(Address).Value);
        }

        [Fact]
        public void CreateRandomInformationObject_WithoutStrategyPersistsARandomValue()
        {
            var dp = Register(Iec104DataTypes.M_ME_NC_1, SimulationMode.Static);
            registry.SetValue(Address, new IecValueFloatObject(7));

            factory.CreateRandomInformationObject(dp);

            Assert.IsType<IecValueFloatObject>(registry.Get(Address).Value);
            Assert.NotEqual(7f, ((IecValueFloatObject)registry.Get(Address).Value).Value);
        }

        [Fact]
        public void CreateInformationObjectWithValue_DoesNotOverwriteTheStoredValue()
        {
            var dp = Register(Iec104DataTypes.M_ME_NC_1);
            registry.SetValue(Address, new IecValueFloatObject(1));

            factory.CreateInformationObjectWithValue(dp, new IecValueFloatObject(2));

            Assert.Equal(1, Numeric(registry.Get(Address).Value));
        }

        [Fact]
        public void CreateInformationObjectWithValue_RejectsUnsupportedTypes()
        {
            var dp = new Iec104DataPoint(Address, Iec104DataTypes.C_SC_NA_1);

            Assert.Throws<NotImplementedException>(
                () => factory.CreateInformationObjectWithValue(dp, new IecSinglePointValueObject(true)));
        }

        private static double Numeric(IecValueObject value) => value switch
        {
            IecValueFloatObject fv => fv.Value,
            IecValueScaledObject sv => sv.Value.Value,
            IecIntValueObject iv => iv.Value,
            _ => throw new InvalidOperationException($"Not numeric: {value.GetType().Name}")
        };
    }
}
