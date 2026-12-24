// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Infrastructure.Reminders;
using Xunit;
namespace Aegis.Application.Tests;

public sealed class SpokenReminderReasonTests
{
    [Fact]
    public void ReasonIsKeptPerDeviceAndClearedWhenThatDeviceClaims()
    {
        var context = new ReminderDeliveryContext(TimeProvider.System);
        var laptop = Guid.NewGuid();
        var phone = Guid.NewGuid();
        Assert.Null(context.LastReason(laptop));

        context.RecordReason(laptop, "phone_not_home");
        context.RecordReason(phone, "no_eligible_device");
        Assert.Equal("phone_not_home", context.LastReason(laptop));
        Assert.Equal("no_eligible_device", context.LastReason(phone));

        context.RecordReason(laptop, null);
        Assert.Null(context.LastReason(laptop));
        Assert.Equal("no_eligible_device", context.LastReason(phone));
    }

    [Theory]
    [InlineData("in_call")]
    [InlineData("hands_free_open")]
    [InlineData("background_blocked")]
    [InlineData("output_muted")]
    [InlineData("do_not_disturb")]
    [InlineData("spoken_off")]
    public void ThePhoneCanReportEachOfItsOwnGates(string reason) => Assert.Contains(reason, SpokenReminderClaims.DeviceReasons);
}
