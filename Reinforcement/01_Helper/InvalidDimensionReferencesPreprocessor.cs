using Autodesk.Revit.DB;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    internal sealed class InvalidDimensionReferencesPreprocessor : IFailuresPreprocessor
    {
        private readonly HashSet<ElementId> _createdDimensions = new HashSet<ElementId>();
        private readonly HashSet<ElementId> _handledDimensions = new HashSet<ElementId>();

        internal int HandledCount => _handledDimensions.Count;

        internal void AttachTo(Transaction transaction)
        {
            FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(this);
            transaction.SetFailureHandlingOptions(options);
        }

        internal void Track(Dimension dimension)
        {
            if (dimension != null)
                _createdDimensions.Add(dimension.Id);
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            if (!accessor.IsTransactionBeingCommitted())
                return FailureProcessingResult.Continue;

            var dimensionsToDelete = new HashSet<ElementId>();
            bool resolved = false;
            foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
            {
                if (!BuiltInFailures.DimensionFailures.DimensionReferencesInvalid.Equals(failure.GetFailureDefinitionId()))
                    continue;

                ICollection<ElementId> ids = failure.GetFailingElementIds();
                if (ids.Count == 0 || ids.Any(id => !_createdDimensions.Contains(id)))
                    continue;

                if (failure.HasResolutions() && accessor.GetAttemptedResolutionTypes(failure).Count == 0
                    && accessor.IsFailureResolutionPermitted(failure))
                {
                    accessor.ResolveFailure(failure);
                    _handledDimensions.UnionWith(ids);
                    resolved = true;
                }
                else
                {
                    dimensionsToDelete.UnionWith(ids);
                }
            }

            // Revit may remove additional failures after applying its standard resolution.
            if (resolved)
                return FailureProcessingResult.ProceedWithCommit;

            var remaining = dimensionsToDelete.ToList();
            if (remaining.Count == 0 || !accessor.IsElementsDeletionPermitted(remaining))
                return FailureProcessingResult.Continue;

            accessor.DeleteElements(remaining);
            _createdDimensions.ExceptWith(remaining);
            _handledDimensions.UnionWith(remaining);
            return FailureProcessingResult.ProceedWithCommit;
        }
    }
}
