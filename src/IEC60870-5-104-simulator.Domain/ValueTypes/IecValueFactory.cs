using IEC60870_5_104_simulator.Domain;

namespace IEC60870_5_104_simulator.Domain.ValueTypes
{
    /// <summary>
    /// Builds the value object that matches a datapoint type from a plain number.
    /// Steps round to the nearest position, scaled values truncate to int, float and
    /// normalised measurements keep the float.
    /// </summary>
    public static class IecValueFactory
    {
        public static IecValueObject FromNumber(Iec104DataTypes type, double value)
        {
            if (type.IsStepPosition())      return new IecIntValueObject((int)Math.Round(value));
            if (type.IsScaledMeasurement()) return new IecValueScaledObject(new ScaledValueRecord((int)value));
            if (type.IsFloatValue())        return new IecValueFloatObject((float)value);

            throw new NotSupportedException($"{type} has no numeric representation");
        }
    }
}
