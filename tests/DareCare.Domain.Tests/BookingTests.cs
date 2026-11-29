using DareCare.Domain;
using DareCare.Domain.Entities;
using Xunit;

namespace DareCare.Domain.Tests;

public sealed class BookingTests
{
    [Fact]
    public void NewBooking_IsPending()
    {
        var booking = new Booking();
        Assert.Equal(BookingStatus.Pending, booking.Status);
    }

    [Fact]
    public void AcceptedVisit_CanProgressToCompletion()
    {
        var booking = new Booking();
        booking.TransitionTo(BookingStatus.Accepted);
        booking.TransitionTo(BookingStatus.InProgress);
        booking.TransitionTo(BookingStatus.Completed);
        Assert.Equal(BookingStatus.Completed, booking.Status);
    }

    [Theory]
    [InlineData(BookingStatus.Accepted)]
    [InlineData(BookingStatus.Rejected)]
    [InlineData(BookingStatus.Cancelled)]
    public void Pending_CanTransitionToSupportedOutcomes(BookingStatus next)
    {
        var booking = new Booking();
        booking.TransitionTo(next);
        Assert.Equal(next, booking.Status);
    }

    [Theory]
    [InlineData(BookingStatus.Completed)]
    [InlineData(BookingStatus.InProgress)]
    [InlineData(BookingStatus.Pending)]
    public void Pending_RejectsIllegalTransition(BookingStatus next)
    {
        var booking = new Booking();
        Assert.Throws<InvalidOperationException>(() => booking.TransitionTo(next));
    }

    [Fact]
    public void Reschedule_PreservesPriceAndId_AndRequiresReacceptance()
    {
        var booking = new Booking { AvailabilitySlotId = Guid.NewGuid(), PriceAtBooking = 650 };
        booking.TransitionTo(BookingStatus.Accepted);
        var id = booking.Id;
        var version = booking.Version;
        var newSlot = Guid.NewGuid();
        booking.RescheduleTo(newSlot);
        Assert.Equal(id, booking.Id);
        Assert.Equal(650m, booking.PriceAtBooking);
        Assert.Equal(newSlot, booking.AvailabilitySlotId);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        Assert.NotEqual(version, booking.Version);
        booking.TransitionTo(BookingStatus.Accepted);
        Assert.Equal(BookingStatus.Accepted, booking.Status);
    }

    [Fact]
    public void Reschedule_DoesNotChangeTerminalOrStartedVisit()
    {
        var booking = new Booking { AvailabilitySlotId = Guid.NewGuid() };
        var slot = booking.AvailabilitySlotId;
        booking.TransitionTo(BookingStatus.Accepted);
        booking.TransitionTo(BookingStatus.InProgress);
        Assert.Throws<InvalidOperationException>(() => booking.RescheduleTo(Guid.NewGuid()));
        Assert.Equal(slot, booking.AvailabilitySlotId);
        booking.TransitionTo(BookingStatus.Completed);
        Assert.Throws<InvalidOperationException>(() => booking.RescheduleTo(Guid.NewGuid()));
    }

    [Fact]
    public void Reschedule_RejectsSameOrEmptySlot()
    {
        var booking = new Booking { AvailabilitySlotId = Guid.NewGuid() };
        Assert.Throws<ArgumentException>(() => booking.RescheduleTo(Guid.Empty));
        Assert.Throws<ArgumentException>(() => booking.RescheduleTo(booking.AvailabilitySlotId));
    }

    [Fact]
    public void Completed_CannotBeCancelled()
    {
        var booking = new Booking();
        booking.TransitionTo(BookingStatus.Accepted);
        booking.TransitionTo(BookingStatus.InProgress);
        booking.TransitionTo(BookingStatus.Completed);
        Assert.Throws<InvalidOperationException>(() => booking.TransitionTo(BookingStatus.Cancelled));
    }
}
