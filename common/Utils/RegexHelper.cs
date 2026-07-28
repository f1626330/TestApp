using System.Text.RegularExpressions;

namespace Findy.Common.Utils;

/// <summary>
/// Provides some regular expression operations on text content.
/// </summary>
public class RegexHelper
{
    /// <summary>
    /// Get the value of a field from the specified text content
    /// </summary>
    /// <param name="sourceStr"></param>
    /// <param name="fieldName"></param>
    /// <returns></returns>
    public static int? GetFieldValue(string sourceStr, string fieldName)
    {        
        string pattern = $@"({Regex.Escape(fieldName)}\d+)";
        var input = sourceStr.Replace(" ", "").ToLower();
        var match = Regex.Match(input, pattern);
        if (match.Success)
        {
            string matchedStr = match.Value;
            string numStr = matchedStr[fieldName.Length..];
            if (int.TryParse(numStr, out int result))
            {
                return result;
            }
        }

        return null;
    }
}
