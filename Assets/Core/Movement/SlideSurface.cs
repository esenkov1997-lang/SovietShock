using UnityEngine;

namespace Movement
{
	// Ярлык "по этой поверхности скользят". Вешается на объект с коллайдером (или на родителя группы коллайдеров —
	// дочерние наследуют), как SoundSurface. Скользить начинают только там, где наклон не меньше MinAngle из настроек,
	// так что можно пометить модель целиком.
	public class SlideSurface : MonoBehaviour
	{
		[Tooltip("Как скользить по этой поверхности. Один ассет переиспользуется на всех поверхностях одного вида")]
		public SlideSurfaceSettings Settings;

		// настройки скольжения для коллайдера — ближайший SlideSurface вверх по иерархии; null, если не помечен
		public static SlideSurfaceSettings Find(Collider collider)
		{
			if (collider == null) return null;
			SlideSurface surface = collider.GetComponentInParent<SlideSurface>();
			return surface != null ? surface.Settings : null;
		}
	}
}
