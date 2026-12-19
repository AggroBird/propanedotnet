using System;

namespace PropaneDotNet.Core
{
    public class PropaneException : Exception
    {
        public PropaneException()
        {

        }
        public PropaneException(string? message) : base(message)
        {

        }
        public PropaneException(string? message, Exception? innerException) : base(message, innerException)
        {

        }
    }
}