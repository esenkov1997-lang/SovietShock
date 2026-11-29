using UnityEngine;

namespace Movement
{
	// Математика скольжения без привязки к конкретному контроллеру: проверка поверхности под ногами и шаг скорости.
	// Игрок (StarterAssets.FirstPersonController) вызывает её из своего Move; движение врагов сможет вызвать то же самое,
	// когда скольжение понадобится им — сами правила и настройки (SlideSurfaceSettings) от этого не меняются.
	//
	// Скорость здесь горизонтальная (как у контроллеров проекта); по склону её "ведёт" PlaneVerticalSpeed.
	public static class SlopeSlide
	{
		// Нормаль самой грани в точке касания. Нормаль контакта капсулы (или SphereCast) на ребре между гранями —
		// усреднённая, ни то ни другое, а угол склона нужен точный: короткий Raycast в точку касания берёт настоящую.
		// Опору саму по себе контроллер берёт из своих контактов (CharacterController → OnControllerColliderHit),
		// а не из отдельной пробы: прижатая гравитацией капсула утоплена в пол на Skin Width, и проба из-под неё
		// стартует уже внутри склона — SphereCast такой коллайдер не видит
		public static Vector3 GetFaceNormal(Collider collider, Vector3 point, Vector3 contactNormal)
		{
			Vector3 rayOrigin = point + contactNormal * 0.05f;
			return collider.Raycast(new Ray(rayOrigin, -contactNormal), out RaycastHit face, 0.1f) ? face.normal : contactNormal;
		}

		// Настройки скольжения, если по этой поверхности при этом наклоне надо скользить; иначе null
		public static SlideSurfaceSettings GetActiveSettings(Collider collider, Vector3 normal)
		{
			SlideSurfaceSettings settings = SlideSurface.Find(collider);
			if (settings == null) return null;

			float angle = Vector3.Angle(normal, Vector3.up);
			// почти вертикальная грань — это стена, а не склон
			return angle >= settings.MinAngle && angle < 89f ? settings : null;
		}

		// Один шаг скорости скольжения.
		// velocity — текущая горизонтальная скорость, wishDirection — направление от управления (горизонтальное,
		// длина 0..1), gravity — гравитация персонажа (отрицательная, как у FirstPersonController)
		public static Vector3 Step(Vector3 velocity, Vector3 normal, Vector3 wishDirection, SlideSurfaceSettings settings,
			float gravity, float deltaTime)
		{
			velocity.y = 0f;

			float angle = Vector3.Angle(normal, Vector3.up) * Mathf.Deg2Rad;
			float sin = Mathf.Sin(angle);
			float cos = Mathf.Cos(angle);

			Vector3 downhill = new Vector3(normal.x, 0f, normal.z);
			if (downhill.sqrMagnitude < 1e-6f) return velocity; // ровный пол — скатываться некуда
			downhill.Normalize();

			float g = Mathf.Abs(gravity) * settings.GravityScale;

			// гравитация вдоль склона (g·sin), спроецированная на горизонталь (·cos)
			velocity += downhill * (g * sin * cos * deltaTime);

			// управление: вбок — рулит, вверх по склону — тормозит, вниз — ничего не добавляет (разгоняет склон)
			float along = Vector3.Dot(wishDirection, downhill);
			Vector3 lateralWish = wishDirection - downhill * along;
			velocity += lateralWish * (settings.SteerAcceleration * deltaTime);

			// поперечная составляющая гаснет — скольжение выравнивается вниз по склону
			float downhillSpeed = Vector3.Dot(velocity, downhill);
			Vector3 lateral = velocity - downhill * downhillSpeed;
			lateral *= Mathf.Exp(-settings.SideDamping * deltaTime);
			velocity = downhill * downhillSpeed + lateral;

			// трение и торможение клавишей противоположны движению, а не направлены вверх по склону —
			// поэтому только уменьшают скорость до нуля и никогда не тянут персонажа вверх
			float decel = g * settings.Friction * cos * cos;
			if (along < 0f) decel += settings.BrakeAcceleration * -along;
			velocity = Vector3.MoveTowards(velocity, Vector3.zero, decel * deltaTime);

			return Vector3.ClampMagnitude(velocity, settings.MaxSpeed);
		}

		// Вертикальная скорость, при которой горизонтальное движение идёт ровно по плоскости склона — чтобы персонаж
		// катился по поверхности, а не "слетал" с неё на каждом кадре
		public static float PlaneVerticalSpeed(Vector3 horizontalVelocity, Vector3 normal)
		{
			if (normal.y < 0.01f) return 0f;
			return -(normal.x * horizontalVelocity.x + normal.z * horizontalVelocity.z) / normal.y;
		}
	}
}
