#nullable enable
using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

// Unity 的 netstandard2.1 没有这个类型，但 Roslyn 按全名识别，补上即生效。
// 将来若切到 .NET 6+ 运行时，真实类型会存在，避免 CS0433 重复定义。
#if !NET6_0_OR_GREATER
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
    public sealed class CallerArgumentExpressionAttribute : Attribute
    {
        public CallerArgumentExpressionAttribute(string parameterName) => ParameterName = parameterName;
        public string ParameterName { get; }
    }
}
#endif

namespace Bliss.Base
{
    
    /// <summary>
    /// ExceptionThrow 辅助方法
    /// 因为Unity的IL2CPP编译器不支持C# 11的静态抽象接口方法，所以这里使用了一个静态类来实现类似的功能。
    /// 这个类提供了一个静态方法ThrowIfArgumentNull，用于在参数
    /// </summary>
    public static class ExceptionThrowHelper
    {
        #region ArgumentException 
        
        // ---------------------------------------------------------------- null

        // 注意：这里故意用 object 而不是泛型，原因见文档「坑 2」
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfNull([NotNull] object? argument, [CallerArgumentExpression("argument")] string? paramName = null)
        {
            if (argument is null) ThrowArgumentNull(paramName);
        }
        
        // -------------------------------------------------------------- string

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfNullOrEmpty([NotNull] string? argument, [CallerArgumentExpression("argument")] string? paramName = null)
        {
            if (string.IsNullOrEmpty(argument)) ThrowNullOrEmpty(argument, paramName);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfNullOrWhiteSpace([NotNull] string? argument, [CallerArgumentExpression("argument")] string? paramName = null)
        {
            if (string.IsNullOrWhiteSpace(argument)) ThrowNullOrWhiteSpace(argument, paramName);
        }
        
        #endregion


        #region ArgumentOutOfRangeException
        // Unity 是 C# 9，没有泛型数学（static abstract），只能按类型写重载

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfNegative(int value, [CallerArgumentExpression("value")] string? paramName = null)
        {
            if (value < 0) ThrowOutOfRange(value, paramName, string.Format(ExceptionString.ArgumentOutOfRange_Generic_MustBeNonNegative, paramName, value));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfNegative(float value, [CallerArgumentExpression("value")] string? paramName = null)
        {
            if (value < 0f) ThrowOutOfRange(value, paramName, string.Format(ExceptionString.ArgumentOutOfRange_Generic_MustBeNonNegative, paramName, value));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfZero(int value, [CallerArgumentExpression("value")] string? paramName = null)
        {
            if (value == 0) ThrowOutOfRange(value, paramName, string.Format(ExceptionString.ArgumentOutOfRange_Generic_MustBeNonZero, paramName, value));
        }
        
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfZero(float value, [CallerArgumentExpression("value")] string? paramName = null)
        {
            if (value == 0f) ThrowOutOfRange(value, paramName, string.Format(ExceptionString.ArgumentOutOfRange_Generic_MustBeNonZero, paramName, value));
        }
        
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfGreaterThan(int value, int threshold, [CallerArgumentExpression("value")] string? paramName = null)
        {
            if (value > threshold)
                ThrowOutOfRange(value, paramName, string.Format(ExceptionString.ArgumentOutOfRange_Generic_MustBeLessOrEqual, paramName, value, threshold));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowIfLessThan(int value, int threshold, [CallerArgumentExpression("value")] string? paramName = null)
        {
            if (value < threshold)
                ThrowOutOfRange(value, paramName, string.Format(ExceptionString.ArgumentOutOfRange_Generic_MustBeGreaterOrEqual, paramName, value, threshold));
        }

        #endregion
        
        // ------------------------------------------------------------ 冷路径

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowArgumentNull(string? paramName)
            => throw new ArgumentNullException(paramName);

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowNullOrEmpty(string? argument, string? paramName)
        {
            if (argument is null) throw new ArgumentNullException(paramName);
            throw new ArgumentException(ExceptionString.Argument_EmptyString, paramName);
        }

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowNullOrWhiteSpace(string? argument, string? paramName)
        {
            if (argument is null) throw new ArgumentNullException(paramName);
            throw new ArgumentException(ExceptionString.Argument_EmptyOrWhiteSpaceString, paramName);
        }

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowOutOfRange(object? actual, string? paramName, string message)
            => throw new ArgumentOutOfRangeException(paramName, actual, message);
    }

    /// <summary>
    /// from https://github.com/dotnet/runtime/blob/c0c8a26dd8949129f38de6b5bd7bb0ef4354e3de/src/libraries/System.Private.CoreLib/src/Resources/Strings.resx#L1979
    /// </summary>
    internal static class ExceptionString
    {
        public const string Argument_EmptyString = "The value cannot be an empty string.";
        public const string Argument_EmptyOrWhiteSpaceString = "The value cannot be an empty string or composed entirely of whitespace.";
        public const string ArgumentOutOfRange_Generic_MustBeNonZero = "{0} ('{1}') must be a non-zero value.";
        public const string ArgumentOutOfRange_Generic_MustBeNonNegative = "{0} ('{1}') must be a non-negative value.";
        public const string ArgumentOutOfRange_Generic_MustBeLessOrEqual = "{0} ('{1}') must be less than or equal to '{2}'.";
        public const string ArgumentOutOfRange_Generic_MustBeLess = "{0} ('{1}') must be less than '{2}'.";
        public const string ArgumentOutOfRange_Generic_MustBeGreaterOrEqual = "{0} ('{1}') must be greater than or equal to '{2}'.";
        public const string ArgumentOutOfRange_Generic_MustBeGreater = "{0} ('{1}') must be greater than '{2}'.";
    }
}