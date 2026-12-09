using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;

namespace SmartSqlTools.Views
{
    public partial class ToolBox
    {
        public ToolBox()
        {
            InitializeComponent();
            DataContext = this;
        }
    }
}
