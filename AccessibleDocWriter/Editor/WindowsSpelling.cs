using System;
using System.Runtime.InteropServices;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// Adds a word to the user's own word list in Windows, through the spell checking service that is
/// part of Windows (8 and later). The text boxes' spell checking can suggest, correct and ignore,
/// but has no way to add a word; this is that one step. The list belongs to the user and to
/// Windows: other programs that use the same service know the word afterwards too.
/// </summary>
internal static class WindowsSpelling
{
    /// <summary>True when the word is now in the user's word list for the language; false when Windows would not take it.</summary>
    public static bool Add(string word, string languageTag)
    {
        if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(languageTag))
        {
            return false;
        }

        object? made = null;
        ISpellChecker? checker = null;
        try
        {
            made = new SpellCheckerFactoryClass();
            var factory = (ISpellCheckerFactory)made;
            if (!factory.IsSupported(languageTag))
            {
                return false;
            }

            checker = factory.CreateSpellChecker(languageTag);
            checker.Add(word.Trim());
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException or System.IO.FileNotFoundException)
        {
            return false; // no such service on this Windows, or it refused: the word is not added
        }
        finally
        {
            if (checker is not null)
            {
                Marshal.ReleaseComObject(checker);
            }

            if (made is not null)
            {
                Marshal.ReleaseComObject(made);
            }
        }
    }

    /// <summary>
    /// The words of a text the service does not know in a language, as places in the text. Null when the
    /// text could not be checked: Windows has no proofing tools for the language, or the service did not answer.
    /// </summary>
    public static System.Collections.Generic.List<(int Start, int Length)>? Check(string text, string languageTag)
    {
        var found = new System.Collections.Generic.List<(int Start, int Length)>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return found;
        }

        if (string.IsNullOrWhiteSpace(languageTag))
        {
            return null;
        }

        object? made = null;
        ISpellChecker? checker = null;
        IEnumSpellingError? errors = null;
        try
        {
            made = new SpellCheckerFactoryClass();
            var factory = (ISpellCheckerFactory)made;
            if (!factory.IsSupported(languageTag))
            {
                return null;
            }

            checker = factory.CreateSpellChecker(languageTag);
            errors = checker.Check(text);
            for (int guard = 0; guard < 2000 && errors.Next(out var error) == 0 && error is not null; guard++)
            {
                try
                {
                    int start = (int)error.StartIndex(), length = (int)error.Length();
                    if (start >= 0 && length > 0 && start + length <= text.Length)
                    {
                        found.Add((start, length));
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(error);
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException or System.IO.FileNotFoundException)
        {
            return null;
        }
        finally
        {
            foreach (object? com in new object?[] { errors, checker, made })
            {
                if (com is not null)
                {
                    Marshal.ReleaseComObject(com);
                }
            }
        }
    }

    // The service's interfaces as Windows declares them (spellcheck.h). Only what is called is spelled
    // out; the methods before it in each interface are named so that the ones called stand in their place.

    [ComImport]
    [Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
    private class SpellCheckerFactoryClass
    {
    }

    [ComImport]
    [Guid("8E018A9D-2415-4677-BF08-794EA61F94BB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        void SupportedLanguagesUnused();

        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);

        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
    }

    [ComImport]
    [Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        void LanguageTagUnused();

        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);

        void SuggestUnused();

        void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport]
    [Guid("803E3BD4-2828-4410-8290-418D1D73C762")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        /// <summary>0 with the next error; 1 with none when the list is at its end.</summary>
        [PreserveSig]
        int Next([MarshalAs(UnmanagedType.Interface)] out ISpellingError? error);
    }

    [ComImport]
    [Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint StartIndex();

        uint Length();
    }
}
