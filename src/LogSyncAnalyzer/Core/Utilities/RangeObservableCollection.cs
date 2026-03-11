using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace LogSyncAnalyzer.Core.Utilities
{
    /// <summary>
    /// ObservableCollection'ın toplu ekleme ve değiştirme desteği olan versiyonu.
    /// Her Add çağrısında UI bildirim göndermek yerine,
    /// AddRange ile tek bir Reset bildirimi gönderir.
    /// </summary>
    public class RangeObservableCollection<T> : ObservableCollection<T>
    {
        private bool _suppressNotification = false;

        public void AddRange(IEnumerable<T> items)
        {
            _suppressNotification = true;
            foreach (var item in items)
                Items.Add(item);
            _suppressNotification = false;
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public void ReplaceAll(IEnumerable<T> items)
        {
            _suppressNotification = true;
            Items.Clear();
            foreach (var item in items)
                Items.Add(item);
            _suppressNotification = false;
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
        {
            if (!_suppressNotification)
                base.OnCollectionChanged(e);
        }
    }
}
