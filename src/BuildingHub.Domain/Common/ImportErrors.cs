namespace BuildingHub.Domain.Common;

/// <summary>What can be wrong with an imported Excel file and its rows (R-0020 FR-7, FR-8). The first four refuse the
/// file; the others are of one row. What only bank statements can have is in <see cref="BankImport.BankImportErrors"/>.</summary>
public static class ImportErrors
{
    /// <summary>Not an <c>.xlsx</c> workbook, a damaged one, or one with a password.</summary>
    public const string Unreadable = "import.unreadable";

    /// <summary>The workbook has no sheet of the expected name with the expected columns.</summary>
    public const string SheetMissing = "import.sheet_missing";

    public const string TooManyRows = "import.too_many_rows";

    /// <summary>Rows with errors are left, so nothing was saved.</summary>
    public const string HasErrors = "import.has_errors";

    /// <summary>The row's person is not in the building.</summary>
    public const string PersonUnknown = "import.person_unknown";

    /// <summary>Several records have the row's name: the code tells them apart.</summary>
    public const string PersonAmbiguous = "import.person_ambiguous";

    /// <summary>The row's code and name are of different people.</summary>
    public const string PersonMismatch = "import.person_mismatch";

    /// <summary>The file gives one identifier to different people.</summary>
    public const string IdentifierConflict = "import.identifier_conflict";

    /// <summary>Excel kept a long number as a quantity and replaced its last digits with zeros.</summary>
    public const string DigitsLost = "import.digits_lost";
}

/// <summary>What the manager should look at in an imported row, without refusing it.</summary>
public static class ImportWarnings
{
    /// <summary>The name is spelled differently from the record it was taken for.</summary>
    public const string NameSpelling = "import.name_spelling";

    /// <summary>An earlier row says the same; this one is dropped.</summary>
    public const string DuplicateRow = "import.duplicate_row";

    /// <summary>The person has the identifier already; the row is dropped.</summary>
    public const string AlreadySaved = "import.already_saved";

    public const string CheckDigitsWrong = "import.check_digits_wrong";

    /// <summary>The cell is a quantity and not text, so zeros at the beginning may be missing.</summary>
    public const string NumberCell = "import.number_cell";

    /// <summary>The building pays someone else at this number.</summary>
    public const string OthersPaymentDetail = "import.others_payment_detail";
}
