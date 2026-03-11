using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LogSyncAnalyzer.ViewModels.Base
{
    /// <summary>
    /// Tüm ViewModel'lerin türediği temel sınıf.
    /// INotifyPropertyChanged implementasyonu ile WPF data binding desteği sağlar.
    /// </summary>
    public abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// Property değişikliklerini UI'a bildirir.
        /// CallerMemberName ile property adını otomatik alır.
        /// </summary>
        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>
        /// Property değerini günceller ve değiştiyse UI'ı bilgilendirir.
        /// </summary>
        /// <returns>Değer değiştiyse true.</returns>
        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }
    }
}
