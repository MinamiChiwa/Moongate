using MabiTool.Modules.Rooms.Domain;
using Xunit;

namespace MabiTool.Rooms.Tests;

public sealed class RoomClockTests
{
    [Fact]
    public void EstimatesOffsetFromFourTimestampSample()
    {
        var clock = new FakeClock(104);
        var roomClock = new RoomClock(clock);

        Assert.True(roomClock.AddSample(100, 112, 113, 104));

        var estimate = Assert.IsType<ClockEstimate>(roomClock.Estimate);
        Assert.Equal(10.5, estimate.OffsetMs, 5);
        Assert.Equal(3, estimate.RoundTripMs, 5);
        Assert.Equal(1.5, estimate.UncertaintyMs, 5);
        Assert.Equal(0, estimate.AgeMs, 5);
    }

    [Fact]
    public void RejectsInvalidSamplesAndExpiresOldOnes()
    {
        var clock = new FakeClock(104);
        var roomClock = new RoomClock(clock);

        Assert.False(roomClock.AddSample(double.NaN, 0, 0, 0));
        Assert.False(roomClock.AddSample(100, 90, 90, 80));
        Assert.Null(roomClock.Estimate);

        Assert.True(roomClock.AddSample(100, 100, 100, 100));
        clock.NowMs += 10_001;
        Assert.Null(roomClock.Estimate);
    }

    [Fact]
    public void KeepsLowLatencyOffsetSamplesAndResetsOnEpochChange()
    {
        var clock = new FakeClock(100);
        var roomClock = new RoomClock(clock);
        Assert.True(roomClock.AddSample(90, 100, 100, 100));
        Assert.True(roomClock.AddSample(90, 120, 120, 100));
        Assert.Equal(15, roomClock.Estimate!.OffsetMs, 5);

        roomClock.Reset();

        Assert.Null(roomClock.Estimate);
    }

    [Fact]
    public void PreparationQualityFollowsTheLatestSampleRatherThanTheLowestLatencyOne()
    {
        var clock = new FakeClock(0);
        var roomClock = new RoomClock(clock);
        var quality = new RoomClockInputTimingQuality();
        // 往返最短的样本最早到，之后每 0.5 秒一次、往返略长：连接正常，不能因为最好的样本旧了就拒绝开始。
        for (var i = 0; i <= 16; i++)
        {
            clock.NowMs = i * 500;
            var trip = i == 0 ? 10 : 24;
            Assert.True(roomClock.AddSample(clock.NowMs - trip, clock.NowMs - trip / 2d, clock.NowMs - trip / 2d, clock.NowMs));
            Assert.Null(quality.ValidateForPreparation("round", roomClock, 0));
        }
        Assert.Equal((8000d, 0d), (roomClock.Estimate!.AgeMs, roomClock.Estimate.LatestSampleAgeMs));
        // 校时停了 3 秒以上才算中断。
        clock.NowMs += 3001;
        Assert.Equal("room.clockQualityInsufficient", quality.ValidateForPreparation("round", roomClock, 0));
    }

    private sealed class FakeClock(double nowMs) : IMonotonicClock
    {
        public double NowMs { get; set; } = nowMs;
    }
}
