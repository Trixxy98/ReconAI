using ReconAI.Application.Normalization;

namespace ReconAI.Tests.Normalization;

public class TextNormalizerTests
{
    [Theory]
    [InlineData("TRF ABC ENTERPRISE 151026", "ABC ENTERPRISE")]
    [InlineData("PAYMENT - ABC ENT", "ABC ENT")]
    [InlineData("Payment to XYZ Trading Sdn Bhd INV-2026-12465", "XYZ TRADING")]
    [InlineData("IBG CR XYZ TRADING SDN BH", "XYZ TRADING")]
    [InlineData("DUITNOW CR TERATAI CATERING S", "TERATAI CATERING")]
    [InlineData("Receipt from Mawar Travel & Tours INV-2026-10001", "MAWAR TRAVEL TOURS")]
    [InlineData("Cheque 300123 to Kasturi Engineering", "KASTURI ENGINEERING")]
    [InlineData("Deposit in transit - Orkid Medical Supplies", "ORKID MEDICAL SUPPLIES")]
    [InlineData("SERVICE CHG", "SERVICE CHG")]
    [InlineData("CHQ DEP", null)]
    [InlineData("IBG CR UNKNOWN 4821", "UNKNOWN")]
    [InlineData("   ", null)]
    public void Descriptions_reduce_to_the_counterparty(string input, string? expected) =>
        Assert.Equal(expected, TextNormalizer.NormalizeDescription(input));

    [Theory]
    [InlineData("INV-2026-12465", null, "INV202612465")]
    [InlineData(" inv 2026/12465 ", null, "INV202612465")]
    [InlineData("", "Payment to XYZ Trading INV-2026-12465", "INV202612465")]
    [InlineData(null, "Cheque 300123 to Kasturi Engineering", "CHQ300123")]
    [InlineData("CHQ300123", "Cheque 300123 to Kasturi Engineering", "CHQ300123")]
    [InlineData("", "PAYMENT - ABC ENT", null)]
    [InlineData("DD201955", "DIRECT DEBIT DELIMA PACKAGING S", "DD201955")]
    public void References_are_canonical_and_fall_back_to_the_description(string? reference, string? description, string? expected) =>
        Assert.Equal(expected, TextNormalizer.NormalizeReference(reference, description));

    [Theory]
    [InlineData("ABC ENTERPRISE", "ABC ENT", 1.0)]
    [InlineData("SINAR JAYA HARDWAR", "SINAR JAYA HARDWARE", 1.0)]
    [InlineData("HARMONI CLEANING", "HARMONI CLEANING SERVICES", 0.8)]
    [InlineData("XYZ TRADING", "ABC ENTERPRISE", 0.0)]
    [InlineData("AB CD", "ABC CDE", 0.0)]   // 2-letter prefixes are too short to count
    [InlineData("ABC", null, 0.0)]
    public void Similarity_tolerates_abbreviation_and_truncation(string? a, string? b, double expected) =>
        Assert.Equal((decimal)expected, TextNormalizer.Similarity(a, b));

    [Fact]
    public void Similarity_is_symmetric_and_uses_each_token_once()
    {
        Assert.Equal(TextNormalizer.Similarity("ABC ABC", "ABC"), TextNormalizer.Similarity("ABC", "ABC ABC"));
        Assert.Equal(0.6667m, TextNormalizer.Similarity("ABC ABC", "ABC"));
    }
}
