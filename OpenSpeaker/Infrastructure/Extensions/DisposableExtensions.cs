namespace OpenSpeaker.Infrastructure.Extensions
{
	internal static class DisposableExtensions
	{
		public static T DisposeWith<T>(this T disposable, ICollection<IDisposable> collection) where T : IDisposable
		{
			collection.Add(disposable);
			return disposable;
		}
	}
}
