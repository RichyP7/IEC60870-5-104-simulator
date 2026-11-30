using IEC60870_5_104_simulator.Domain;
using IEC60870_5_104_simulator.Domain.Interfaces;
using IEC60870_5_104_simulator.Domain.ValueTypes;
using IEC60870_5_104_simulator.Infrastructure.Interfaces;
using lib60870.CS101;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace IEC60870_5_104_simulator.Infrastructure
{
    internal class CyclicSimulationService : ICyclicSimulationService
    {
        private readonly IASDUDispatcher _dispatcher;
        private readonly IInformationObjectFactory _factory;
        private readonly IDatapointRegistry _registry;
        private readonly ILogger<CyclicSimulationService> _logger;

        // Per-datapoint profile cycle index (wraps on each tick)
        private readonly ConcurrentDictionary<IecAddress, int> _profileIndices = new();

        private const int MaxInformationObjectsPerASDU = 20;

        public CyclicSimulationService(
            IASDUDispatcher dispatcher,
            IInformationObjectFactory factory,
            IDatapointRegistry registry,
            ILogger<CyclicSimulationService> logger)
        {
            _dispatcher = dispatcher;
            _factory = factory;
            _registry = registry;
            _logger = logger;
        }

        public int SimulateCyclicValues(IEnumerable<Iec104DataPoint> datapoints, int cycleTimeMs)
        {
            var allPoints = datapoints.ToList();
            var pointsById = allPoints.Where(dp => dp.Id != null).ToDictionary(dp => dp.Id!);

            var nonCounterCyclic = GetNonCounterCyclicDataPoints(allPoints);

            var energyCounters = allPoints
                .Where(dp => !dp.Frozen && dp.Mode == SimulationMode.EnergyCounter).ToList();

            var allPeriodicPoints = nonCounterCyclic.Concat(energyCounters).ToList();
            var asduLists = CreateDistinctAsdus(allPeriodicPoints)
                .ToDictionary(kv => kv.Key, kv => new List<ASDU> { kv.Value });

            foreach (var dp in nonCounterCyclic)
                TrySimulateDataPoint(dp, () => AddInformationObjectToAsdus(asduLists, dp));

            foreach (var dp in energyCounters)
            {
                TrySimulateDataPoint(dp, () =>
                {
                    IecValueObject newValue = AccumulateCounter(dp, pointsById, cycleTimeMs);
                    AppendToAsdus(asduLists, dp, _factory.CreateInformationObjectWithValue(dp, newValue));
                });
            }

            foreach (var dp in allPoints.Where(dp => !dp.Frozen && dp.Mode == SimulationMode.CounterOnDemand))
                TrySimulateDataPoint(dp, () => AccumulateCounter(dp, pointsById, cycleTimeMs));

            return _dispatcher.Send(asduLists.SelectMany(kv => kv.Value));
        }

        private void TrySimulateDataPoint(Iec104DataPoint dp, Action simulate)
        {
            try
            {
                simulate();
            }
            catch (KeyNotFoundException)
            {
                _logger.LogDebug(
                    "Skipping datapoint Ca={Ca} Oa={Oa}: no longer present in the registry (probably deleted)",
                    dp.Address.StationaryAddress, dp.Address.ObjectAddress);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Simulation step failed for datapoint Ca={Ca} Oa={Oa} (mode {Mode}): {Message}",
                    dp.Address.StationaryAddress, dp.Address.ObjectAddress, dp.Mode, ex.Message);
            }
        }

        /// <summary>
        /// Computes the next counter value using the linked power point's current reading,
        /// clamps to configured bounds, persists to the registry, and returns the new value object.
        /// </summary>
        private IecValueObject AccumulateCounter(
            Iec104DataPoint dp,
            Dictionary<string, Iec104DataPoint> pointsById,
            int cycleTimeMs)
        {
            // Read the current accumulated value from the registry.
            double current = ExtractNumericValue(_registry.Get(dp.Address).Value) ?? dp.BaseValue ?? 0.0;
            double powerKw = 0.0;
            if (!string.IsNullOrEmpty(dp.LinkedDataPointId))
            {
                if (pointsById.TryGetValue(dp.LinkedDataPointId, out var powerPoint))
                {
                    double? resolved = ExtractNumericValue(powerPoint.Value);
                    if (!resolved.HasValue)
                        throw new InvalidOperationException(
                            $"Counter '{dp.Id}': linked point '{dp.LinkedDataPointId}' has a non-numeric value type. Fix the datapoint configuration.");
                    powerKw = resolved.Value;
                }
                else
                {
                    throw new InvalidOperationException(
                        $"Counter '{dp.Id}': LinkedDataPointId '{dp.LinkedDataPointId}' does not exist in the current datapoints. Fix the datapoint configuration.");
                }
            }

            double cycleHours = cycleTimeMs / 1000.0 / 3600.0;
            double newValue = current + (powerKw / 1000.0) * cycleHours;
            newValue = Math.Clamp(newValue, dp.MinValue ?? double.MinValue, dp.MaxValue ?? double.MaxValue);

            IecValueObject valueObj = WrapCounterValue(dp, newValue);
            _registry.SetValue(dp.Address, valueObj);
            return valueObj;
        }

        /// <summary>Extracts a numeric double from any supported IecValueObject, or null for unsupported types.</summary>
        private static double? ExtractNumericValue(IecValueObject? value) => value switch
        {
            IecValueFloatObject fv => fv.Value,
            IecValueScaledObject sv => sv.Value.Value,
            IecIntValueObject iv => iv.Value,
            _ => null
        };

        /// <summary>Wraps a computed counter value into the correct IecValueObject for the datapoint's type.</summary>
        private static IecValueObject WrapCounterValue(Iec104DataPoint dp, double value) =>
            dp.Iec104DataType.IsScaledMeasurement()
                ? new IecValueScaledObject(new ScaledValueRecord((int)value))
                : new IecValueFloatObject((float)value);

        /// <summary>Appends an already-computed InformationObject to the correct ASDU list, splitting when full.</summary>
        private void AppendToAsdus(
            Dictionary<(int Ca, Iec104DataTypes TypeId), List<ASDU>> asduLists,
            Iec104DataPoint dataPoint,
            InformationObject ioa)
        {
            var list = asduLists[(dataPoint.Address.StationaryAddress, dataPoint.Iec104DataType)];
            var currentAsdu = list.Last();
            if (currentAsdu.NumberOfElements >= MaxInformationObjectsPerASDU)
            {
                currentAsdu = _dispatcher.CreateAsdu(currentAsdu.Ca, CauseOfTransmission.PERIODIC);
                list.Add(currentAsdu);
            }
            currentAsdu.AddInformationObject(ioa);
        }

        /// <summary>
        /// Creates an InformationObject for <paramref name="dataPoint"/>, persisting the new value,
        /// and appends it to the appropriate ASDU in <paramref name="asduLists"/>.
        /// </summary>
        private void AddInformationObjectToAsdus(Dictionary<(int Ca, Iec104DataTypes TypeId), List<ASDU>> asduLists, Iec104DataPoint dataPoint)
        {
            InformationObject ioa = dataPoint.Mode switch
            {
                SimulationMode.Periodic => _factory.CreateInformationObjectWithValue(
                    dataPoint, _registry.Get(dataPoint.Address).Value),
                SimulationMode.Profile => CreateProfileInformationObject(dataPoint),
                _ => _factory.CreateRandomInformationObject(dataPoint)
            };

            AppendToAsdus(asduLists, dataPoint, ioa);
        }

        /// <summary>
        /// Advances the profile index for this datapoint and returns the next value from its inline
        /// ProfileValues array. Persists the value to the registry and wraps the index.
        /// Falls back to the stored value when ProfileValues is empty.
        /// </summary>
        private InformationObject CreateProfileInformationObject(Iec104DataPoint dataPoint)
        {
            var values = dataPoint.ProfileValues;
            if (values == null || values.Length == 0)
                return _factory.CreateInformationObjectWithValue(
                    dataPoint, _registry.Get(dataPoint.Address).Value);

            int index = _profileIndices.AddOrUpdate(
                dataPoint.Address, 0,
                (_, current) => (current + 1) % values.Length);
            float profileValue = values[index];
            IecValueObject value = CreateValueObjectFromProfile(dataPoint.Iec104DataType, profileValue);
            _registry.SetValue(dataPoint.Address, value);
            return _factory.CreateInformationObjectWithValue(dataPoint, value);
        }

        private static IEnumerable<Iec104DataPoint> GetNonCounterCyclicDataPoints(IEnumerable<Iec104DataPoint> datapoints)
        {
            // EnergyCounter and CounterOnDemand are intentionally excluded here — they must be
            // computed in a separate phase after all linked power-point values are fresh in the registry.
            return datapoints.Where(dp =>
                !dp.Frozen &&
                dp.Mode is SimulationMode.RandomWalk
                         or SimulationMode.Periodic
                         or SimulationMode.Profile
                         or SimulationMode.GaussianNoise
                         or SimulationMode.PeriodicWave);
        }

        private IEnumerable<KeyValuePair<(int Ca, Iec104DataTypes TypeId), ASDU>> CreateDistinctAsdus(IEnumerable<Iec104DataPoint> datapoints)
        {
            return datapoints
                .GroupBy(dp => (Ca: dp.Address.StationaryAddress, TypeId: dp.Iec104DataType))
                .Select(g => new KeyValuePair<(int Ca, Iec104DataTypes TypeId), ASDU>(
                    g.Key,
                    _dispatcher.CreateAsdu(g.Key.Ca, CauseOfTransmission.PERIODIC)))
                .ToList();
        }

        private static IecValueObject CreateValueObjectFromProfile(Iec104DataTypes dataType, float profileValue)
        {
            if (dataType.IsStepPosition() || dataType.IsScaledMeasurement() || dataType.IsFloatValue())
                return IecValueFactory.FromNumber(dataType, profileValue);

            throw new NotSupportedException($"PredefinedProfile mode is not supported for data type {dataType}");
        }
    }
}
