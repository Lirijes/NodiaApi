using NodiaApi.Extraction;

namespace NodiaApi.Tests;

/// <summary>
/// Städning och kontroll av produktdata – samma regler för AI:ns förslag och användarens
/// korrigeringar. Ren enhetstest. Leverantörer och produkter är påhittade.
/// </summary>
public class ProductDataValidatorTests
{
    private static readonly ProductData Valid = new(
        SupplierName: "Fjällbo Verktyg AB",
        ProductName: "Skruvdragare FX-200",
        ArticleNumber: "FX-200-SE",
        Description: "Sladdlös skruvdragare, 18 V.");

    private const string SourceText = """
        Fjällbo Verktyg AB
        Produktblad

        Skruvdragare FX-200
        Art.nr: FX-200-SE
        Sladdlös skruvdragare med två batterier.
        """;

    // ------------------------------------------------------------------ godkänd data

    [Fact]
    public void Valid_product_has_no_issues()
    {
        var result = ProductDataValidator.Validate(Valid, SourceText);

        Assert.Empty(result.Issues);
        Assert.True(result.CanBeApproved);
        Assert.Equal(Valid, result.Product);
    }

    [Fact]
    public void Description_is_optional()
    {
        var result = ProductDataValidator.Validate(Valid with { Description = null });

        Assert.Empty(result.Issues);
        Assert.True(result.CanBeApproved);
    }

    // ------------------------------------------------------------------ städning

    [Fact]
    public void Whitespace_is_collapsed_and_trimmed_in_single_line_fields()
    {
        var result = ProductDataValidator.Validate(Valid with
        {
            SupplierName = "  Fjällbo\tVerktyg \r\n AB ",
            ProductName = "Skruvdragare FX-200", // hårt mellanslag
        });

        Assert.Equal("Fjällbo Verktyg AB", result.Product.SupplierName);
        Assert.Equal("Skruvdragare FX-200", result.Product.ProductName);
    }

    [Fact]
    public void Control_and_invisible_characters_are_removed()
    {
        var result = ProductDataValidator.Validate(Valid with
        {
            SupplierName = "Fjäll\0bo Verktyg AB",
            ArticleNumber = "FX-​200-­SE", // nollbreddsmellanslag och mjukt bindestreck
        });

        Assert.Equal("Fjällbo Verktyg AB", result.Product.SupplierName);
        Assert.Equal("FX-200-SE", result.Product.ArticleNumber);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Description_keeps_paragraphs_but_not_extra_blank_lines()
    {
        var result = ProductDataValidator.Validate(Valid with
        {
            Description = "\n  Rad ett  \r\nRad två\n\n\n\n Nytt   stycke \n\n",
        });

        Assert.Equal("Rad ett\nRad två\n\nNytt stycke", result.Product.Description);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t​")]
    public void Blank_values_become_null(string blank)
    {
        var result = ProductDataValidator.Validate(new ProductData(blank, blank, blank, blank));

        Assert.Equal(new ProductData(null, null, null, null), result.Product);
    }

    [Fact]
    public void Validating_cleaned_data_again_changes_nothing()
    {
        var messy = new ProductData(" Fjällbo  AB ", "FX​-200", " FX-200 ", "a\n\n\nb ");
        var first = ProductDataValidator.Validate(messy);

        var second = ProductDataValidator.Validate(first.Product);

        Assert.Equal(first.Product, second.Product);
        Assert.Equal(first.Issues, second.Issues);
    }

    // ------------------------------------------------------------------ obligatoriska fält

    public static TheoryData<ProductData, string> MissingRequiredFields => new()
    {
        { Valid with { SupplierName = null }, ProductFields.SupplierName },
        { Valid with { ProductName = null }, ProductFields.ProductName },
        { Valid with { SupplierName = "   " }, ProductFields.SupplierName },
    };

    [Theory]
    [MemberData(nameof(MissingRequiredFields))]
    public void Missing_required_field_blocks_approval(ProductData product, string field)
    {
        var result = ProductDataValidator.Validate(product, SourceText);

        var issue = Assert.Single(result.Issues);
        Assert.Equal(new ProductFieldIssue(field, ProductIssueCode.Required), issue);
        Assert.True(issue.BlocksApproval);
        Assert.False(result.CanBeApproved);
    }

    [Fact]
    public void Ai_answer_without_any_values_reports_every_required_field()
    {
        var result = ProductDataValidator.Validate(new ProductData(null, null, null, null), SourceText);

        ProductFieldIssue[] expected =
        [
            new(ProductFields.SupplierName, ProductIssueCode.Required),
            new(ProductFields.ProductName, ProductIssueCode.Required),
        ];
        Assert.Equal(expected, result.Issues);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Article_number_is_optional(string? articleNumber)
    {
        // AI:n hittade inget artikelnummer – det ska bli null och inte hindra godkännande.
        var result = ProductDataValidator.Validate(Valid with { ArticleNumber = articleNumber }, SourceText);

        Assert.Null(result.Product.ArticleNumber);
        Assert.Empty(result.Issues);
        Assert.True(result.CanBeApproved);
    }

    // ------------------------------------------------------------------ längd

    public static TheoryData<string, int> LengthLimits => new()
    {
        { ProductFields.SupplierName, ProductDataLimits.MaxSupplierNameChars },
        { ProductFields.ProductName, ProductDataLimits.MaxProductNameChars },
        { ProductFields.ArticleNumber, ProductDataLimits.MaxArticleNumberChars },
        { ProductFields.Description, ProductDataLimits.MaxDescriptionChars },
    };

    [Theory]
    [MemberData(nameof(LengthLimits))]
    public void Value_at_the_length_limit_is_accepted(string field, int maxChars)
    {
        var result = ProductDataValidator.Validate(WithField(field, new string('A', maxChars)));

        Assert.Empty(result.Issues);
    }

    [Theory]
    [MemberData(nameof(LengthLimits))]
    public void Value_over_the_length_limit_blocks_approval(string field, int maxChars)
    {
        var result = ProductDataValidator.Validate(WithField(field, new string('A', maxChars + 1)));

        Assert.Equal(new ProductFieldIssue(field, ProductIssueCode.TooLong), Assert.Single(result.Issues));
        Assert.False(result.CanBeApproved);
    }

    [Fact]
    public void Length_is_measured_after_cleaning()
    {
        var padded = "  " + new string('A', ProductDataLimits.MaxProductNameChars) + "  ";

        Assert.Empty(ProductDataValidator.Validate(Valid with { ProductName = padded }).Issues);
    }

    // ------------------------------------------------------------------ artikelnummer

    [Theory]
    [InlineData("FX-200-SE")]
    [InlineData("12345")]
    [InlineData("A")]
    [InlineData("ab.12_3/4")]
    [InlineData("FX 200 SE")]
    [InlineData("ÅÄÖ-1")]                // svenska bokstäver
    [InlineData("Größe-12")]             // tyska
    [InlineData("Артикул 5")]            // kyrilliska
    [InlineData("型番-700")]              // japanska
    [InlineData("Café-1")]         // bokstav + kombinerande accent
    [InlineData("FX–200")]               // tankstreck, vanligt i PDF-text
    [InlineData("FX#200")]
    [InlineData("12,5:3")]
    [InlineData("A+B")]
    [InlineData("FX-200 (SE)")]
    public void Valid_article_numbers_are_accepted(string articleNumber) =>
        Assert.Empty(ProductDataValidator.Validate(Valid with { ArticleNumber = articleNumber }).Issues);

    [Theory]
    [InlineData("-FX200")]      // måste börja med bokstav/siffra
    [InlineData("FX200.")]      // måste sluta med bokstav, siffra eller ")"
    [InlineData("(FX200)")]
    [InlineData("FX<200>")]
    [InlineData("FX\"200")]
    [InlineData("FX'200")]
    [InlineData("FX;200")]
    [InlineData("FX{200}")]
    [InlineData("FX[200]")]
    [InlineData("FX|200")]
    [InlineData("FX@200")]
    [InlineData("FX*200")]
    [InlineData("FX%200")]
    [InlineData("FX=200")]
    [InlineData("FX\\200")]
    [InlineData("FX`200")]
    [InlineData("FX&200")]
    [InlineData("FX200!")]
    [InlineData("FX\U0001F527200")]    // emoji
    [InlineData("FX\0200")]            // NUL
    [InlineData("FX\u0007200")]        // klocka (BEL)
    [InlineData("\u001B[31mFX200")]    // terminalfärgkod (ESC)
    public void Invalid_article_numbers_block_approval(string articleNumber)
    {
        var result = ProductDataValidator.Validate(Valid with { ArticleNumber = articleNumber });

        Assert.Equal(
            new ProductFieldIssue(ProductFields.ArticleNumber, ProductIssueCode.InvalidFormat),
            Assert.Single(result.Issues));
        Assert.False(result.CanBeApproved);
    }

    [Fact]
    public void Too_long_article_number_gets_one_issue_not_two()
    {
        var result = ProductDataValidator.Validate(Valid with
        {
            ArticleNumber = new string('<', ProductDataLimits.MaxArticleNumberChars + 1),
        });

        Assert.Equal(
            new ProductFieldIssue(ProductFields.ArticleNumber, ProductIssueCode.TooLong),
            Assert.Single(result.Issues));
    }

    [Fact]
    public void Line_breaks_and_tabs_in_article_number_count_as_spaces()
    {
        // PDF-text bryter ofta rader mitt i ett värde – det är inte ett otillåtet styrtecken.
        var result = ProductDataValidator.Validate(Valid with { ArticleNumber = "FX-200\r\n\tSE" });

        Assert.Equal("FX-200 SE", result.Product.ArticleNumber);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Article_number_of_only_control_characters_is_rejected_not_dropped()
    {
        var result = ProductDataValidator.Validate(Valid with { ArticleNumber = "\0\u0007" });

        Assert.Equal(
            new ProductFieldIssue(ProductFields.ArticleNumber, ProductIssueCode.InvalidFormat),
            Assert.Single(result.Issues));
        Assert.False(result.CanBeApproved);
    }

    // ------------------------------------------------------------------ finns värdet i dokumentet?

    [Fact]
    public void Invented_values_get_a_warning_that_does_not_block_approval()
    {
        // AI:n har "hittat på" ett artikelnummer som inte står i dokumentet.
        var result = ProductDataValidator.Validate(Valid with { ArticleNumber = "FX-999" }, SourceText);

        var issue = Assert.Single(result.Issues);
        Assert.Equal(new ProductFieldIssue(ProductFields.ArticleNumber, ProductIssueCode.NotFoundInSource), issue);
        Assert.False(issue.BlocksApproval);
        Assert.True(result.CanBeApproved);
    }

    [Theory]
    [InlineData(ProductFields.SupplierName, "Påhittat Bolag AB")]
    [InlineData(ProductFields.ProductName, "Borrmaskin X1")]
    [InlineData(ProductFields.ArticleNumber, "ZZ-1")]
    public void Supplier_product_name_and_article_number_are_checked_against_the_document(string field, string value)
    {
        var result = ProductDataValidator.Validate(WithField(field, value), SourceText);

        Assert.Equal(new ProductFieldIssue(field, ProductIssueCode.NotFoundInSource), Assert.Single(result.Issues));
    }

    [Fact]
    public void Description_is_not_checked_against_the_document()
    {
        // Beskrivningen får formuleras om av AI:n.
        var result = ProductDataValidator.Validate(Valid with { Description = "Kraftfull och lätt." }, SourceText);

        Assert.Empty(result.Issues);
    }

    [Theory]
    [InlineData("fx-200-se")]            // annat skiftläge
    [InlineData("FX-200- SE")]           // PDF-texten bröt mitt i
    public void Matching_ignores_case_and_whitespace(string articleNumber) =>
        Assert.Empty(ProductDataValidator.Validate(Valid with { ArticleNumber = articleNumber }, SourceText).Issues);

    [Fact]
    public void Matching_tolerates_how_pdf_text_encodes_characters()
    {
        // I PDF-text är "fi" ofta en ligatur och "å" ibland "a" + kombinerande ring.
        const string pdfText = "Fjällbo Profíl AB\nProﬁl-skruv P-10";
        var product = new ProductData("Fjällbo Profíl AB", "Profil-skruv P-10", "P-10", null);

        Assert.Empty(ProductDataValidator.Validate(product, pdfText).Issues);
    }

    [Fact]
    public void Text_split_across_lines_in_the_document_is_found()
    {
        const string pdfText = "Skruvdragare\nFX-200 från Fjällbo\nVerktyg AB, art.nr FX-200-\nSE";

        Assert.Empty(ProductDataValidator.Validate(Valid with { Description = null }, pdfText).Issues);
    }

    [Fact]
    public void Without_source_text_no_document_check_is_made()
    {
        // T.ex. när användaren sparar sina korrigeringar.
        var result = ProductDataValidator.Validate(Valid with { ArticleNumber = "FX-999" }, sourceText: null);

        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Missing_field_does_not_also_get_a_document_warning()
    {
        var result = ProductDataValidator.Validate(Valid with { ProductName = null }, SourceText);

        Assert.Equal(new ProductFieldIssue(ProductFields.ProductName, ProductIssueCode.Required), Assert.Single(result.Issues));
    }

    [Fact]
    public void Null_input_is_a_programming_error() =>
        Assert.Throws<ArgumentNullException>(() => ProductDataValidator.Validate(null!));

    private static ProductData WithField(string field, string value) => field switch
    {
        ProductFields.SupplierName => Valid with { SupplierName = value },
        ProductFields.ProductName => Valid with { ProductName = value },
        ProductFields.ArticleNumber => Valid with { ArticleNumber = value },
        ProductFields.Description => Valid with { Description = value },
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };
}
