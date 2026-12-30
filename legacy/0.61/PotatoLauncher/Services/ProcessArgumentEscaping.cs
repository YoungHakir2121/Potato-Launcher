using System.Text;

namespace PotatoLauncher.Services
{
    /// <summary>Quotes one argument using the Windows C runtime command-line rules.</summary>
    public static class ProcessArgumentEscaping
    {
        public static string Quote(string value)
        {
            if (value == null) value = "";

            var result = new StringBuilder();
            result.Append('"');
            int backslashes = 0;

            foreach (char character in value)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                if (character == '"')
                {
                    result.Append('\\', backslashes * 2 + 1);
                    result.Append('"');
                    backslashes = 0;
                    continue;
                }

                result.Append('\\', backslashes);
                result.Append(character);
                backslashes = 0;
            }

            // Backslashes immediately before the closing quote must be doubled.
            result.Append('\\', backslashes * 2);
            result.Append('"');
            return result.ToString();
        }
    }
}
