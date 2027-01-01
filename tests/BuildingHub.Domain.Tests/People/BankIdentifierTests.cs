using BuildingHub.Domain.People;

namespace BuildingHub.Domain.Tests.People;

/// <summary>Reading, comparing and masking bank identifiers (R-0020 FR-1 to FR-3, FR-9). Synthetic values.</summary>
public sealed class BankIdentifierTests
{
    [Theory]
    [Trait("AC", "R-0020.AC-1")]
    [InlineData("۶۰۳۷ ۹۹۱۲ ۳۴۵۶ ۷۸۹۰.", BankIdentifierKind.Card, "6037991234567890")]
    [InlineData("6037-9912-3456-7890", BankIdentifierKind.Card, "6037991234567890")]
    [InlineData("\u200E6037991234567890\u200F", BankIdentifierKind.Card, "6037991234567890")]
    [InlineData("6037\u00A09912\t3456 7890", BankIdentifierKind.Card, "6037991234567890")]
    [InlineData("ir59 0990 0000 0000 0100 2003 01", BankIdentifierKind.Iban, "IR590990000000000100200301")]
    [InlineData("٠١٠٠٢٠١٤٠٨", BankIdentifierKind.Account, "0100201408")]
    [InlineData("  حسن   نمونه. ", BankIdentifierKind.NameAlias, "حسن نمونه")]
    [InlineData("علي رضايي", BankIdentifierKind.NameAlias, "علی رضایی")]
    [InlineData("پوز ۱۲۳۴۵۶", BankIdentifierKind.NameAlias, "پوز 123456")]
    public void Text_is_normalised_and_its_kind_found(string text, BankIdentifierKind kind, string value)
    {
        var read = CheckedBankIdentifier.Read(text).Value;
        Assert.Equal((kind, value), (read.Kind, read.Value));
    }

    [Theory]
    [InlineData("علی رضایی", "علي رضايي")]
    [InlineData("فاطمهٔ نمونه", "فاطمة نمونه")]
    [InlineData("مینا فرضی", "مینا‌فرضی")]
    public void Spellings_of_a_name_are_one_identifier(string one, string other) =>
        Assert.Equal(CheckedBankIdentifier.Read(one).Value.SearchKey, CheckedBankIdentifier.Read(other).Value.SearchKey);

    [Theory]
    [InlineData(null, "validation.required")]
    [InlineData(" . ", "validation.required")]
    [InlineData("1234", "validation.invalid_format")]
    [InlineData("IR59 0990 0000", "validation.invalid_format")]
    [InlineData("1234567890123456789012345", "validation.invalid_format")]
    [InlineData("0100/2014/08", "validation.invalid_format")]
    [InlineData("ء 0100201408", "validation.invalid_format")]
    public void What_is_neither_a_number_nor_a_name_is_refused(string? text, string code)
    {
        var error = Assert.Single(CheckedBankIdentifier.Read(text).Errors);
        Assert.Equal((code, "identifier"), (error.Code, error.Field));
    }

    [Fact]
    public void A_name_has_a_longest_length() =>
        Assert.Equal("validation.too_long", CheckedBankIdentifier.Read(new string('ن', CheckedBankIdentifier.MaxLength + 1)).Errors[0].Code);

    [Theory]
    [Trait("AC", "R-0020.AC-5")]
    [InlineData("IR000000000000000000000000", false)]
    [InlineData("IR590990000000000100200301", true)]
    [InlineData("6219860000000019", true)]
    [InlineData("6219860000000018", false)]
    [InlineData("0100201408", true)]
    [InlineData("حسن نمونه", true)]
    public void Wrong_check_digits_are_told_but_not_refused(string text, bool valid) =>
        Assert.Equal(valid, CheckedBankIdentifier.Read(text).Value.HasValidCheckDigits);

    [Theory]
    [Trait("AC", "R-0020.AC-6")]
    [InlineData("6219860000000018", "0018")]
    [InlineData("مینا فرضی نمونه", "مونه")]
    [InlineData("رضا", "ا")]
    [InlineData("ن", "")]
    public void A_mask_shows_at_most_four_characters_and_never_a_whole_name(string text, string shown) =>
        Assert.Equal(shown, PartyBankIdentifier.Of(1, CheckedBankIdentifier.Read(text).Value).Last4);
}
