using FluentAssertions;
using MediaMatch.Application.Services;

namespace MediaMatch.Application.Tests.Services;

public sealed class SafeNamingAdjustmentTests
{
    [Theory]
    [InlineData("Episode title", "Cat's in the Bag...", "Cat's in the Bag")]
    [InlineData("Movie title", "x' became 'y/z", "x' became 'y-z")]
    [InlineData("A metadata value", "AC/DC", "AC-DC")]
    public void TryParse_FormattedAdjustment_RecoversFieldAndBothValues(
        string field,
        string original,
        string adjusted)
    {
        var message = SafeNamingAdjustment.Format(field, original, adjusted);

        SafeNamingAdjustment.TryParse(message, out var parsedField, out var parsedOriginal, out var parsedAdjusted)
            .Should().BeTrue();
        parsedField.Should().Be(field);
        parsedOriginal.Should().Be(original);
        parsedAdjusted.Should().Be(adjusted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"Destination already exists: C:\Library\Show - S01E01.mkv")]
    [InlineData("Destination segment 'Episode title was adjusted for safe file naming: 'A/B' became 'A-B'")]
    [InlineData("Episode title was adjusted for safe file naming: 'A/B' became 'C-D'")]
    [InlineData("Episode title was adjusted for safe file naming: 'A/B' became 'A-B")]
    [InlineData("Episode title was adjusted for safe file naming: 'A/B' became '")]
    public void IsAdjustment_OtherDiagnostics_AreNotNotes(string? message)
    {
        SafeNamingAdjustment.IsAdjustment(message).Should().BeFalse();
    }
}
