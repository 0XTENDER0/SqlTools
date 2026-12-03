using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Utilities;
using System.ComponentModel.Composition;
using System.Windows.Media;

namespace SqlTools.Classifiers
{
    // Names and default colours are unchanged from the original extension. Every one of them can be customised
    // under Tools > Options > Environment > Fonts and Colors ("Sql-...").
    // The Order attribute is also unchanged: it is what makes these win over the C# "string" colour.

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Keyword")]
    [Name("Sql-Keyword")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlKeywordFormat : ClassificationFormatDefinition
    {
        public SqlKeywordFormat()
        {
            DisplayName = "Sql-Keyword";
            ForegroundColor = new Color() { R = 78, G = 154, B = 239 }; // Bluish color that is visible in light and dark default themes
            IsBold = true;
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-DataType")]
    [Name("Sql-DataType")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlDataTypeFormat : ClassificationFormatDefinition
    {
        public SqlDataTypeFormat()
        {
            DisplayName = "Sql-DataType";
            ForegroundColor = new Color() { R = 83, G = 160, B = 246 };
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Operator")]
    [Name("Sql-Operator")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlOperatorFormat : ClassificationFormatDefinition
    {
        public SqlOperatorFormat()
        {
            DisplayName = "Sql-Operator";
            ForegroundColor = new Color() { R = 170, G = 170, B = 170 };
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Function")]
    [Name("Sql-Function")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlFunctionFormat : ClassificationFormatDefinition
    {
        public SqlFunctionFormat()
        {
            DisplayName = "Sql-Function";
            ForegroundColor = new Color() { R = 255, G = 65, B = 255 };
            IsBold = true;
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Variable")]
    [Name("Sql-Variable")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlVariableFormat : ClassificationFormatDefinition
    {
        public SqlVariableFormat()
        {
            DisplayName = "Sql-Variable";
            ForegroundColor = new Color() { R = 0, G = 189, B = 0 };
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Literal")]
    [Name("Sql-Literal")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlLiteralFormat : ClassificationFormatDefinition
    {
        public SqlLiteralFormat()
        {
            DisplayName = "Sql-Literal";
            ForegroundColor = new Color() { R = 156, G = 220, B = 254 };
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-StringLiteral")]
    [Name("Sql-StringLiteral")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlStringLiteralFormat : ClassificationFormatDefinition
    {
        public SqlStringLiteralFormat()
        {
            DisplayName = "Sql-StringLiteral";
            ForegroundColor = new Color() { R = 225, G = 224, B = 224 };
            BackgroundColor = new Color() { R = 140, G = 48, B = 48 };
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Comment")]
    [Name("Sql-Comment")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlCommentFormat : ClassificationFormatDefinition
    {
        public SqlCommentFormat()
        {
            DisplayName = "Sql-Comment";
            ForegroundColor = new Color() { R = 168, G = 205, B = 168 };
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Defined")]
    [Name("Sql-Defined")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlDefineFormat : ClassificationFormatDefinition
    {
        public SqlDefineFormat()
        {
            DisplayName = "Sql-Defined";
            ForegroundColor = new Color() { R = 223, G = 153, B = 41 };
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [ClassificationType(ClassificationTypeNames = "Sql-Workflow")]
    [Name("Sql-Workflow")]
    [UserVisible(true)]
    [Order(Before = Priority.High, After = Priority.High)]
    internal sealed class SqlWorkflowFormat : ClassificationFormatDefinition
    {
        public SqlWorkflowFormat()
        {
            DisplayName = "Sql-Workflow";
            ForegroundColor = new Color() { R = 255, G = 69, B = 0 };
        }
    }
}
