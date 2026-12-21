using System;

namespace Bliss.Core
{
    internal static class ConstraintAttributeArgumentValidation
    {
        internal static void validateRequiredType(Type type, string parameterName)
        {
            if (type is null)
            {
                throw new ArgumentNullException(parameterName);
            }
        }

        internal static void validateTypeArray(Type[] types, string parameterName, string nullElementMessage)
        {
            if (types is null)
            {
                throw new ArgumentNullException(parameterName);
            }
            for (int i = 0; i < types.Length; i++)
            {
                if (types[i] is null)
                {
                    throw new ArgumentException(nullElementMessage, parameterName);
                }
            }
        }
    }
}
