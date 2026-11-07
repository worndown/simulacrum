namespace Simulacrum.AI
{
    /// <summary>
    /// Compares models by case-insensitive publisher and ordinal request id.
    /// </summary>
    public sealed class ModelInfoEqualityComparer : IEqualityComparer<IModelInfo>
    {
        /// <summary>
        /// Gets the shared comparer instance.
        /// </summary>
        public static ModelInfoEqualityComparer Instance { get; } = new();

        /// <summary>
        /// Prevents default instance from being created.
        /// </summary>
        private ModelInfoEqualityComparer()
        {
        }

        /// <summary>
        /// Determines whether two model instances represent the same model identity.
        /// </summary>
        /// <param name="x">The first model to compare.</param>
        /// <param name="y">The second model to compare.</param>
        /// <returns>
        /// <see langword="true" /> if both models have the same publisher and id; otherwise, <see langword="false" />.
        /// </returns>
        public bool Equals(IModelInfo? x, IModelInfo? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null || y is null)
            {
                return false;
            }

            return StringComparer.OrdinalIgnoreCase.Equals(x.Publisher, y.Publisher) &&
                StringComparer.Ordinal.Equals(x.Id, y.Id);
        }

        /// <summary>
        /// Returns a hash code for the specified model identity.
        /// </summary>
        /// <param name="obj">The model to hash.</param>
        /// <returns>A hash code based on publisher and id.</returns>
        public int GetHashCode(IModelInfo obj)
        {
            ArgumentNullException.ThrowIfNull(obj);
            return HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Publisher),
                StringComparer.Ordinal.GetHashCode(obj.Id));
        }
    }
}
