using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Utilities;
using System.ComponentModel.Composition;

namespace SqlTools.Classifiers
{
    [Export(typeof(IClassifierProvider))]
    [ContentType("csharp")]
    internal class SqlClassifierProvider : IClassifierProvider
    {
#pragma warning disable 649
        [Import]
        private readonly IClassificationTypeRegistryService ClassificationRegistry;
#pragma warning restore 649

        public IClassifier GetClassifier(ITextBuffer buffer)
        {
            return buffer.Properties.GetOrCreateSingletonProperty(() => new SqlClassifier(buffer, ClassificationRegistry));
        }
    }
}
