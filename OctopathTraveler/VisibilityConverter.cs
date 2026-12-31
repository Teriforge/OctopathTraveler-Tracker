using System;
using System.Globalization;
using System.Windows.Data;

namespace OctopathTraveler
{
    class Num2VisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return System.Convert.ToUInt32(value) > 0 ? "Visible" : "Hidden";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    class Boolean2VisibilityConverter : IValueConverter
    {
        /// <summary>Use Collapsed instead of Hidden for false.</summary>
        public bool Collapse { get; set; }

        /// <summary>Visible when the value is false.</summary>
        public bool Invert { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value is bool b && b) != Invert ? "Visible" : Collapse ? "Collapsed" : "Hidden";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
