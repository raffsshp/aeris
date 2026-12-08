using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Aeris;
internal static class HistoryChart {
    internal static Geometry Draw(HistoryPoint[] points,Func<HistoryPoint,double?> select,DateTimeOffset now,double width,double height,double maximum){
        var geometry=new StreamGeometry();using(var context=geometry.Open()){
            foreach(var line in Segments(points,select,now,width,height,maximum)){context.BeginFigure(line[0],false,false);foreach(var point in line.Skip(1))context.LineTo(point,true,false);}
        }geometry.Freeze();return geometry;
    }
    internal static Point[][] Segments(HistoryPoint[] points,Func<HistoryPoint,double?> select,DateTimeOffset now,double width,double height,double maximum){
            var lines=new List<List<Point>>();List<Point>? line=null;DateTimeOffset previous=DateTimeOffset.MinValue;
            foreach(var point in points){
                double? value=select(point);double age=(now-point.At).TotalSeconds;
                if(value is null || !double.IsFinite(value.Value) || age<0 || age>300){line=null;continue;}
                var position=new Point(Math.Max(0,width)*(1-age/300),Math.Max(0,height)*(1-Math.Clamp(value.Value/maximum,0,1)));
                if(line is null || point.At-previous>TimeSpan.FromSeconds(3)){line=new();lines.Add(line);}
                line.Add(position);previous=point.At;
            }
            return lines.Select(l=>l.ToArray()).ToArray();
    }
}
