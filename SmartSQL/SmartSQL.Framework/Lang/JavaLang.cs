using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SmartSqlTools.Framework.PhysicalDataModel;

namespace SmartSqlTools.Framework.Lang
{
    public class JavaLang : Lang
    {
        public JavaLang(string tbName, string tbComment, List<Column> columns) : base(tbName, tbComment, columns)
        {

        }

        public override string BuildEntity()
        {
            return "";
        }
    }
}
