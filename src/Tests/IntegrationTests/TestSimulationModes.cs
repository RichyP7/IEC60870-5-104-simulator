using FluentAssertions;
using IntegrationTests.TestPreparation;
using lib60870;
using lib60870.CS101;
using lib60870.CS104;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// Verifies, over the wire, what each simulation mode transmits per cycle: which causes of
/// transmission appear, how many information objects arrive, and what they carry.
/// Every mode has its own common address (see SimulationModesTest.json) so one connected
/// client can watch all of them at once and each test filters to the CA it cares about.
/// </summary>
public sealed class TestSimulationModes : BaseWebApplication
{
    private const int CycleTimeMs = 500;

    // A period, not a wait: the assertions need at least two cyclic transmissions to be
    // able to tell "sent once" from "sent every cycle".
    private static readonly TimeSpan ObservationWindow = TimeSpan.FromMilliseconds(CycleTimeMs * 6);

    private readonly CustomWebApplicationFactory<Program> _factory;

    public TestSimulationModes(CustomWebApplicationFactory<Program> factory)
    {
        _factory = factory;
        _factory.UpdateOptionsPath("../../../Configuration/SimulationModesTest.json");
    }

    [Fact]
    public async Task Static_IsNeverTransmittedOnTheCyclicPeriod()
    {
        var observation = await ObserveCyclicFrames();

        observation.FramesFor(101).Should().BeEmpty(
            "a Static datapoint is only transmitted on interrogation");
    }

    [Fact]
    public async Task Periodic_IsTransmittedEveryCycleWithItsStoredValue()
    {
        var observation = await ObserveCyclicFrames();

        var frames = observation.FramesFor(102);
        frames.Should().HaveCountGreaterThanOrEqualTo(2, "the value must be re-sent each cycle");
        frames.Should().OnlyContain(f => f.Cot == CauseOfTransmission.PERIODIC);
        frames.Should().OnlyContain(f => f.Values.Single().Address == 1);
        frames.SelectMany(f => f.Values).Should().OnlyContain(v => v.Number == 1);
    }

    [Fact]
    public async Task RandomWalk_MovesWithinConfiguredBoundsEveryCycle()
    {
        var observation = await ObserveCyclicFrames();

        var frames = observation.FramesFor(103);
        frames.Should().HaveCountGreaterThanOrEqualTo(2);
        frames.Should().OnlyContain(f => f.Cot == CauseOfTransmission.PERIODIC);

        var numbers = frames.SelectMany(f => f.Values).Select(v => v.Number).ToList();
        numbers.Should().OnlyContain(n => n >= 0 && n <= 1000, "MinValue/MaxValue are enforced");
        numbers.Should().Contain(n => Math.Abs(n - 100) > 0.001,
            "RandomWalk steps by up to FluctuationRate, so it must leave the initial value");
    }

    [Fact]
    public async Task GaussianNoise_StaysNearTheBaseValue()
    {
        var observation = await ObserveCyclicFrames();

        var frames = observation.FramesFor(104);
        frames.Should().HaveCountGreaterThanOrEqualTo(2);

        // BaseValue 100 with standard deviation 5 (FluctuationRate). Five sigma is a
        // deliberately generous bound: it still fails if the base value is ignored.
        frames.SelectMany(f => f.Values).Select(v => v.Number).Should().OnlyContain(n =>
            n >= 100 - 5 * 5 && n <= 100 + 5 * 5);
    }

    [Fact]
    public async Task PeriodicWave_IsTransmittedEveryCycleWithinItsAmplitude()
    {
        var observation = await ObserveCyclicFrames();

        var frames = observation.FramesFor(105);
        frames.Should().HaveCountGreaterThanOrEqualTo(2);

        // With a one-hour period the half-sine is almost flat at its trough during the test,
        // so the assertion is on the amplitude bounds rather than on visible movement.
        frames.SelectMany(f => f.Values).Select(v => v.Number).Should().OnlyContain(n =>
            n >= 0 && n <= 200);
    }

    [Fact]
    public async Task Profile_WalksTheConfiguredArrayAndWraps()
    {
        var observation = await ObserveCyclicFrames();

        // ProfileValues [10, 20, 30, 40] is walked one entry per cycle and wraps after four,
        // so six cycles must be enough to see two different entries.
        var numbers = observation.FramesFor(106).SelectMany(f => f.Values).Select(v => v.Number).Distinct().ToList();
        numbers.Should().HaveCountGreaterThanOrEqualTo(2);
        numbers.Should().OnlyContain(n => new[] { 10.0, 20.0, 30.0, 40.0 }.Contains(n));
    }

    [Fact]
    public async Task EnergyCounter_AccumulatesFromTheLinkedPoint()
    {
        var observation = await ObserveCyclicFrames();

        var frames = observation.FramesFor(107);
        frames.Should().HaveCountGreaterThanOrEqualTo(2, "a counter is transmitted every cycle");
        frames.Should().OnlyContain(f => f.Cot == CauseOfTransmission.PERIODIC);

        // Linked point is 1 800 000 W = 1800 kW held for one cycle; the counter integrates it
        // over 500 ms, so each transmission adds 1800 kW * (500/3 600 000) h = 0.25 kWh.
        var numbers = frames.SelectMany(f => f.Values).Select(v => v.Number).ToList();
        var gainPerCycle = 1800.0 * (CycleTimeMs / 1000.0 / 3600.0);

        numbers.Should().BeInAscendingOrder("a counter only ever grows");

        // How many cycles elapse during the window depends on how long the host has been up,
        // so the invariant asserted here is the step between consecutive frames: exactly the
        // energy the linked power contributes in one cycle.
        var steps = numbers.Zip(numbers.Skip(1), (previous, next) => next - previous).ToList();
        steps.Should().OnlyContain(step => Math.Abs(step - gainPerCycle) <= gainPerCycle * 0.01);
    }

    [Fact]
    public async Task CounterOnDemand_AccumulatesSilentlyAndOnlySendsOnInterrogation()
    {
        var observation = await ObserveCyclicFrames();

        observation.FramesFor(108).Should().BeEmpty(
            "CounterOnDemand must not appear on the cyclic period");

        var interrogation = await InterrogateStation(108);
        interrogation.Cot.Should().Be(CauseOfTransmission.INTERROGATED_BY_STATION);
        interrogation.Values.Should().HaveCount(1, "the station has exactly one datapoint");
        interrogation.Values.Single().Number.Should().BeGreaterThan(0,
            "the counter accumulated silently and the interrogation reports the result");
    }

    [Fact]
    public async Task CommandResponse_IsNeverTransmittedOnTheCyclicPeriod()
    {
        var observation = await ObserveCyclicFrames();

        observation.FramesFor(109).Should().BeEmpty(
            "a CommandResponse datapoint is only transmitted after a command");
    }

    [Fact]
    public async Task Measurements_AreBatchedOnePerDatapointNotOnePerFrame()
    {
        var observation = await ObserveCyclicFrames();

        // Three datapoints at the same CA, all Periodic, same type: they belong in one ASDU
        // with three information objects, and the count must match the configured datapoints.
        var frames = observation.FramesFor(111);
        frames.Should().NotBeEmpty();

        foreach (var frame in frames)
        {
            frame.Values.Should().HaveCount(3);
            frame.Values.Select(v => v.Address).Should().BeEquivalentTo(new[] { 1, 2, 3 });
            frame.Values.Select(v => v.Number).Should().BeEquivalentTo(new[] { 1.0, 2.0, 3.0 });
        }
    }

    /// <summary>
    /// Connects a client, lets the untouched periodic traffic run for one observation window,
    /// and returns every frame that arrived with its cause of transmission and values.
    /// </summary>
    private async Task<Observation> ObserveCyclicFrames()
    {
        _factory.CreateClient();

        var observation = new Observation();
        var connection = new Connection(HostName) { DebugOutput = false };
        connection.SetConnectionHandler(ConnectionHandler, null);
        connection.SetASDUReceivedHandler((_, asdu) =>
        {
            observation.Record(asdu);
            return true;
        }, null);

        connection.Connect();
        try
        {
            await Task.Delay(ObservationWindow);
        }
        finally
        {
            connection.Close();
        }

        observation.Frames.Should().NotBeEmpty("the simulator should have sent periodic traffic");
        return observation;
    }

    /// <summary>
    /// Waits for STARTDT to be confirmed. Sending a command before the data transfer is
    /// started makes the client drop it.
    /// </summary>
    private static async Task WaitUntilRunning(Connection connection)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline && !connection.IsRunning)
            await Task.Delay(25);

        connection.IsRunning.Should().BeTrue("STARTDT must be confirmed before sending commands");
    }

    /// <summary>Asks for a general interrogation of one station and returns the answer.</summary>
    private async Task<Observation.Frame> InterrogateStation(int ca)
    {
        var observation = new Observation();
        var connection = new Connection(HostName) { DebugOutput = false };
        connection.SetConnectionHandler(ConnectionHandler, null);
        connection.SetASDUReceivedHandler((_, asdu) =>
        {
            observation.Record(asdu);
            return true;
        }, null);

        connection.Connect();
        try
        {
            await WaitUntilRunning(connection);
            connection.SendInterrogationCommand(CauseOfTransmission.ACTIVATION, ca, 20);

            // Stop waiting as soon as the frame under test is recorded.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline && observation.FramesFor(ca).Count == 0)
                await Task.Delay(50);
        }
        finally
        {
            connection.Close();
        }

        var frames = observation.FramesFor(ca);
        frames.Should().HaveCount(1);
        return frames.Single();
    }

    private sealed class Observation
    {
        private readonly List<Frame> _frames = new();

        public IReadOnlyList<Frame> Frames => _frames;

        public List<Frame> FramesFor(int ca) => _frames.Where(f => f.Ca == ca).ToList();

        /// <summary>Causes of transmission that carry measurement values, as opposed to
        /// acknowledgements of a command we sent.</summary>
        private static readonly CauseOfTransmission[] DataCauses =
        {
            CauseOfTransmission.PERIODIC,
            CauseOfTransmission.INTERROGATED_BY_STATION,
            CauseOfTransmission.SPONTANEOUS
        };

        public void Record(ASDU asdu)
        {
            // An interrogation is acknowledged with ACTIVATION_CON/ACTIVATION_TERMINATION
            // frames that echo the C_IC_NA_1 command as their single information object.
            // Those are not measurements, so they must not be parsed as values.
            if (asdu.NumberOfElements == 0 || !DataCauses.Contains(asdu.Cot))
                return;

            var values = new List<Value>();
            for (int i = 0; i < asdu.NumberOfElements; i++)
                values.Add(Value.Read(asdu.GetElement(i)));

            _frames.Add(new Frame(asdu.Ca, asdu.TypeId, asdu.Cot, values));
        }

        public sealed record Frame(int Ca, TypeID TypeId, CauseOfTransmission Cot, IReadOnlyList<Value> Values);

        public sealed record Value(int Address, double Number)
        {
            public static Value Read(InformationObject io) => io switch
            {
                MeasuredValueShort f => new(io.ObjectAddress, f.Value),
                MeasuredValueScaled s => new(io.ObjectAddress, s.ScaledValue.Value),
                MeasuredValueNormalized n => new(io.ObjectAddress, n.NormalizedValue),
                SinglePointInformation sp => new(io.ObjectAddress, sp.Value ? 1 : 0),
                DoublePointInformation dp => new(io.ObjectAddress, (double)dp.Value),
                StepPositionInformation st => new(io.ObjectAddress, st.Value),
                _ => throw new NotSupportedException($"Unhandled information object {io.GetType().Name}")
            };
        }
    }
}
