using IEC60870_5_104_simulator.Domain;
using IEC60870_5_104_simulator.Domain.Interfaces;
using IEC60870_5_104_simulator.Domain.ValueTypes;
using IEC60870_5_104_simulator.Infrastructure.Interfaces;
using IEC60870_5_104_simulator.Infrastructure.Simulation;
using lib60870.CS101;

namespace IEC60870_5_104_simulator.Infrastructure
{
    public class ObjectFactory : IInformationObjectFactory
    {
        private readonly IInformationObjectTemplate _template;
        private readonly IDatapointRegistry _registry;
        private readonly Random _random = Random.Shared;
        private readonly Dictionary<SimulationMode, ISimulationStrategy> _strategies;

        public ObjectFactory(IInformationObjectTemplate template, IDatapointRegistry registry)
        {
            _template = template;
            _registry = registry;
            _strategies = new Dictionary<SimulationMode, ISimulationStrategy>
            {
                [SimulationMode.GaussianNoise] = new GaussianNoiseStrategy(_random),
                [SimulationMode.PeriodicWave]  = new PeriodicWaveStrategy(_random),
                [SimulationMode.RandomWalk]    = new RandomWalkStrategy(_random),
            };
        }

        public InformationObject CreateRandomInformationObject(Iec104DataPoint dp)
        {
            // Strategies are numeric, so discrete types fall back to a random toggle.
            if (!_strategies.TryGetValue(dp.Mode, out var strategy) || !dp.Iec104DataType.IsAnalogOrStep())
                return CreateWithValue(dp, RandomValue(dp.Iec104DataType));

            double raw = strategy.ComputeValue(dp, GetCurrentNumericValue(dp));
            return CreateWithValue(dp, ValueFromNumber(dp.Iec104DataType, Clamp(dp, raw)));
        }

        public InformationObject CreateInformationObjectWithValue(Iec104DataPoint dp, IecValueObject value)
        {
            return Wrap(dp, value);
        }

        /// <summary>
        /// The one place that maps an IEC-104 type to a lib60870 information object.
        /// </summary>
        private InformationObject Wrap(Iec104DataPoint dp, IecValueObject value) => dp.Iec104DataType switch
        {
            Iec104DataTypes.M_ST_NA_1 or Iec104DataTypes.M_ST_TA_1 or Iec104DataTypes.M_ST_TB_1
                => _template.GetStepposition(dp.Address.ObjectAddress, value, dp.Iec104DataType),

            Iec104DataTypes.M_SP_NA_1 or Iec104DataTypes.M_SP_TA_1 or Iec104DataTypes.M_SP_TB_1
                => _template.GetSinglePoint(dp.Address.ObjectAddress, value, dp.Iec104DataType),

            Iec104DataTypes.M_DP_NA_1 or Iec104DataTypes.M_DP_TA_1 or Iec104DataTypes.M_DP_TB_1
                => _template.GetDoublePoint(dp.Address.ObjectAddress, (IecDoublePointValueObject)value, dp.Iec104DataType),

            Iec104DataTypes.M_ME_NB_1 or Iec104DataTypes.M_ME_TB_1 or Iec104DataTypes.M_ME_TE_1
                => _template.GetMeasuredValueScaled(dp.Address.ObjectAddress, (IecValueScaledObject)value, dp.Iec104DataType),

            Iec104DataTypes.M_ME_NC_1 or Iec104DataTypes.M_ME_TC_1 or Iec104DataTypes.M_ME_TF_1
                => _template.GetMeasuredValueShort(dp.Address.ObjectAddress, (IecValueFloatObject)value, dp.Iec104DataType),

            Iec104DataTypes.M_ME_NA_1 or Iec104DataTypes.M_ME_TA_1 or Iec104DataTypes.M_ME_ND_1
                => _template.GetMeasuredValueNormalized(dp.Address.ObjectAddress, (IecValueFloatObject)value, dp.Iec104DataType),

            _ => throw new NotImplementedException($"{dp.Iec104DataType} is not implemented")
        };

        /// <summary>Persists the value so the next tick and the UI see it, then wraps it for the wire.</summary>
        private InformationObject CreateWithValue(Iec104DataPoint dp, IecValueObject value)
        {
            _registry.SetValue(dp.Address, value);
            return Wrap(dp, value);
        }

        // -----------------------------------------------------------------------
        // Value construction
        // -----------------------------------------------------------------------

        /// <summary>Wraps a computed number in the value object that matches the datapoint's type.</summary>
        private static IecValueObject ValueFromNumber(Iec104DataTypes type, double value)
        {
            if (type.IsStepPosition())      return new IecIntValueObject((int)Math.Round(value));
            if (type.IsScaledMeasurement()) return new IecValueScaledObject(new ScaledValueRecord((int)value));
            if (type.IsFloatValue())        return new IecValueFloatObject((float)value);

            throw new NotImplementedException($"{type} has no numeric representation");
        }

        /// <summary>The value used when no simulation strategy applies to the datapoint's type.</summary>
        private IecValueObject RandomValue(Iec104DataTypes type)
        {
            if (type.IsStepPosition())
                return new IecIntValueObject(_random.Next(StepPositionConst.STEP_POSITION_MIN, StepPositionConst.STEP_POSITION_MAX));
            if (type.IsSinglePoint())
                return new IecSinglePointValueObject(_random.NextDouble() >= 0.5);
            if (type.IsDoublePoint())
                return new IecDoublePointValueObject(_random.NextDouble() >= 0.5 ? IecDoublePointValue.OFF : IecDoublePointValue.ON);
            if (type.IsScaledMeasurement())
                return new IecValueScaledObject(new ScaledValueRecord(_random.Next()));
            if (type.IsFloatValue())
                return new IecValueFloatObject(NextFloat(_random));

            throw new NotImplementedException($"{type} is not implemented");
        }

        private static double Clamp(Iec104DataPoint dp, double value)
        {
            bool isStep = dp.Iec104DataType.IsStepPosition();
            double min = dp.MinValue ?? (isStep ? StepPositionConst.STEP_POSITION_MIN : double.MinValue);
            double max = dp.MaxValue ?? (isStep ? StepPositionConst.STEP_POSITION_MAX : double.MaxValue);
            return Math.Clamp(value, min, max);
        }

        // -----------------------------------------------------------------------
        // Helpers
        // -----------------------------------------------------------------------

        private double GetCurrentNumericValue(Iec104DataPoint dp)
        {
            if (!_registry.Contains(dp.Address))
                return dp.BaseValue ?? 0.0;

            return _registry.Get(dp.Address).Value switch
            {
                IecValueScaledObject sv => sv.Value.Value,
                IecValueFloatObject fv  => fv.Value,
                IecIntValueObject iv    => iv.Value,
                _                       => dp.BaseValue ?? 0.0
            };
        }

        private static float NextFloat(Random random)
        {
            double mantissa = (random.NextDouble() * 2.0) - 1.0;
            double exponent = Math.Pow(2.0, random.Next(-126, 128));
            return (float)(mantissa * exponent);
        }
    }
}
