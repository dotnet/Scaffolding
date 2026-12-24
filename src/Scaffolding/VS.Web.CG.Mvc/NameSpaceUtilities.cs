// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using Microsoft.CodeAnalysis.CSharp;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class NameSpaceUtilities
    {
        private static string GetSafeName(string name)
        {
            char[] chars = name.ToCharArray();
            string result = String.Empty;
            for (int i = 0; i < chars.Length; i++)
            {
                if (!Char.IsDigit(chars[i]) && !Char.IsLetter(chars[i]) && chars[i] != '.')
                {
                    chars[i] = '_';
                }
                result = result + chars[i];
            }
            if (Char.IsDigit(result[0]) || SyntaxFacts.GetKeywordKind(result) != SyntaxKind.None)
            {
                result = "_" + result;
            }
            return result;
        }

        /// <summary>
        /// Converts a namespace name to a safe namespace name.
        /// Prefixes digit-leading and reserved-keyword segments with an underscore.
        /// </summary>
        public static string GetSafeNamespaceName(string namespaceName)
        {
            if (namespaceName == null)
            {
                throw new ArgumentNullException(nameof(namespaceName));
            }

            if (namespaceName.Trim().Length == 0)
            {
                return "_";
            }

            string[] names = namespaceName.Split(new char[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            string name = String.Empty;
            for (int i = 0; i < names.Length; i++)
            {
                if (i != 0)
                {
                    name = name + ".";
                }
                name = name + GetSafeName(names[i]);
            }
            return string.IsNullOrEmpty(name) ? "_" : name;
        }

        /// <summary>
        /// Converts a path like a/b/c/d to namespace like a.b.c.d
        /// </summary>
        public static string GetSafeNamespaceFromPath(string path, string namespacePrefix = null)
        {
            ArgumentNullException.ThrowIfNull(path);
            var namespaceName = path.Replace(Path.DirectorySeparatorChar, '.')
                .Replace(Path.AltDirectorySeparatorChar, '.');
            if (!string.IsNullOrEmpty(namespacePrefix))
            {
                namespaceName = namespacePrefix + "." + namespaceName;
            }

            return GetSafeNamespaceName(namespaceName);
        }
    }
}
