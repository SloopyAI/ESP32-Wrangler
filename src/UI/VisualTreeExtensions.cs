using System.Windows;
using System.Windows.Media;

namespace ESP32_Wrangler.UI
{
    public static class VisualTreeExtensions
    {
        /// <summary>
        /// Finds a parent of a given type in the visual tree.
        /// </summary>
        public static T? FindParent<T>(this DependencyObject child) where T : DependencyObject
        {
            DependencyObject parentObject = VisualTreeHelper.GetParent(child);
            if (parentObject == null) return null;

            if (parentObject is T parent)
                return parent;

            return FindParent<T>(parentObject);
        }
    }
}
