using System;
using System.Collections.Generic;
using System.Linq;

namespace APBeamV28
{
    // All lengths are millimetres. This is detailing, not a structural design solver.
    internal static class BeamRules
    {
        internal static double[] Row(double width, double cover, double tie, double d, int count, bool top)
        {
            if (count < 2 || count > 20 || width <= 0 || cover <= 0 || tie <= 0 || d <= 0)
                throw new ArgumentException("Thông số hàng thép không hợp lệ.");
            double edge = cover + tie + d / 2;
            double pitch = (width - 2 * edge) / (count - 1);
            double min = Math.Max(d, top ? 30 : 25);
            if (pitch - d < min - 0.001)
                throw new ArgumentException("Không đủ khoảng cách thông thủy: " + (pitch-d).ToString("F1") + " mm; yêu cầu sơ bộ " + min + " mm.");
            return Enumerable.Range(0, count).Select(i => edge + i * pitch).ToArray();
        }

        internal static double[] Stations(double length, double offset, double left, double right, double a1, double a2)
        {
            if (length <= 0 || offset <= 0 || offset >= length / 2 || left < offset || right < offset ||
                left + right > length || a1 <= 0 || a2 <= 0)
                throw new ArgumentException("Phân vùng đai không hợp lệ.");
            var result = new List<double>();
            Action<double,double,double> add = (a,b,s) => {
                int n = (int)Math.Ceiling((b-a)/s);
                if (n > 10000) throw new ArgumentException("Quá nhiều đai.");
                if (n == 0) { if(result.Count==0 || Math.Abs(result.Last()-a)>0.001) result.Add(a); return; }
                for(int i=0;i<=n;i++) {
                    double x=a+(b-a)*i/n;
                    if(result.Count==0 || Math.Abs(result.Last()-x)>0.001) result.Add(x);
                }
            };
            add(offset,left,a1); add(left,length-right,a2); add(length-right,length-offset,a1);
            return result.ToArray();
        }
    }
}
