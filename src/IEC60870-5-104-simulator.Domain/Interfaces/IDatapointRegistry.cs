using IEC60870_5_104_simulator.Domain.ValueTypes;

namespace IEC60870_5_104_simulator.Domain.Interfaces
{
    /// <summary>
    /// Owns which measures exist and what their values are. The only writer of a datapoint.
    /// </summary>
    public interface IDatapointRegistry
    {
        /// <summary>Adds a measure. Returns false when the address is already taken.</summary>
        bool Add(Iec104DataPoint datapoint);

        /// <summary>Removes a measure. Returns false when the address is not present.</summary>
        bool Remove(IecAddress address);

        bool Contains(IecAddress address);

        Iec104DataPoint Get(IecAddress address);

        void SetValue(IecAddress address, IecValueObject value);

        void SetMode(IecAddress address, SimulationMode mode);

        /// <summary>
        /// Shifts a step-position value by <paramref name="delta"/>, clamped to the IEC-104 step
        /// range. Returns the value actually stored.
        /// </summary>
        int AdjustStep(IecAddress address, int delta);

        void SetFrozen(IecAddress address, bool frozen);

        /// <summary>A materialised list, so a concurrent add cannot tear an iteration.</summary>
        IReadOnlyList<Iec104DataPoint> Snapshot();
    }
}
