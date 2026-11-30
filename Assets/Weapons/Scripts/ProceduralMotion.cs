using StarterAssets;
using UnityEngine;

namespace Weapons
{
	// Расчёт процедурного покачивания того, что игрок "держит" у камеры: оружие (ProceduralWeaponAnimation), фонарь
	// (Player.ProceduralMotionAnimator) и всё похожее. Сам ничего не двигает — по профилю и состоянию игрока выдаёт
	// смещение и поворот за этот кадр, а владелец кладёт их поверх своей базовой позы. Состояние (фаза шага, пружины,
	// сглаживание) живёт здесь, поэтому у каждого объекта свой экземпляр.
	//
	// Четыре эффекта складываются аддитивно: Look Sway (от мыши), Bobbing (шаги), Impact Spring (прыжок/приземление
	// и внешние толчки), Movement Inertia (старт/остановка). Числа — из WeaponAnimationProfileSO
	public sealed class ProceduralMotion
	{
		// профиль, по которому считается покачивание; null — эффект стоит на месте (Update возвращает ноль)
		public WeaponAnimationProfileSO Profile { get; set; }

		// ---- Look Sway (позиция + поворот от движения мыши) ----
		private Vector3 _swayPosition;
		private Quaternion _swayRotation = Quaternion.identity;

		// ---- Bobbing (фигура Лиссажу по фазе шага) ----
		private float _bobPhase;
		private float _bobBlend;
		// сглаженный множитель состояния (ходьба/спринт/присед/прицел) — см. UpdateBob
		private float _bobStateMultiplier = 1f;

		// ---- Impact Spring (затухающая пружина для толчков — прыжок/приземление/что угодно ещё) ----
		private Vector3 _springPosition;
		private Vector3 _springPositionVelocity;
		private Vector3 _springRotationEuler;
		private Vector3 _springRotationVelocity;
		private bool _wasGrounded = true;
		// первый кадр: состояние земли только запоминаем — иначе появление в воздухе дало бы ложный "прыжок"
		private bool _groundStateKnown;

		// ---- Movement Inertia (груз на пружине: отстаёт на старте, проскакивает при остановке) ----
		// общий расчёт с камерой (StarterAssets.MovementInertia), настройки — из профиля
		private readonly MovementInertia _inertia = new MovementInertia();

		// movement — состояние игрока (может быть null: тогда только sway от мыши); look — input.look этого кадра;
		// aimBlend — 0 от бедра .. 1 в прицеле, гасит bob и инерцию по множителям профиля
		public void Update(FirstPersonController movement, Vector2 look, float aimBlend, float deltaTime,
			out Vector3 position, out Quaternion rotation)
		{
			if (Profile == null)
			{
				position = Vector3.zero;
				rotation = Quaternion.identity;
				return;
			}

			DetectJumpAndLanding(movement);

			Vector3 swayOffset = UpdateSway(look, deltaTime, out Quaternion swayRotation);
			Vector3 bobOffset = UpdateBob(movement, aimBlend, deltaTime, out Quaternion bobRotation);
			Vector3 springOffset = UpdateSpring(deltaTime, out Quaternion springRotation);
			Vector3 inertiaOffset = UpdateInertia(movement, aimBlend, deltaTime, out Quaternion inertiaRotation);

			// позиции складываются, повороты перемножаются (кватернионный аналог суммы)
			position = swayOffset + bobOffset + springOffset + inertiaOffset;
			rotation = swayRotation * bobRotation * springRotation * inertiaRotation;
		}

		// ------------------------------------------------------------------
		// Look Sway: объект смещается по X/Y и довора́чивается (Roll/Yaw/Pitch) против направления
		// движения мыши, с плавным сглаживанием — Lerp для позиции, Slerp для поворота
		// ------------------------------------------------------------------
		private Vector3 UpdateSway(Vector2 look, float deltaTime, out Quaternion rotation)
		{
			WeaponAnimationProfileSO p = Profile;

			Vector3 targetPosition = new Vector3(
				Mathf.Clamp(-look.x * p.SwayPositionAmount, -p.MaxSwayPositionOffset, p.MaxSwayPositionOffset),
				Mathf.Clamp(-look.y * p.SwayPositionAmount, -p.MaxSwayPositionOffset, p.MaxSwayPositionOffset),
				0f);

			// pitch — от вертикального движения мыши; yaw и roll — от горизонтального, в одну сторону
			Vector3 targetRotationEuler = new Vector3(
				Mathf.Clamp(look.y * p.SwayRotationAmount, -p.MaxSwayRotationAngle, p.MaxSwayRotationAngle),
				Mathf.Clamp(-look.x * p.SwayRotationAmount, -p.MaxSwayRotationAngle, p.MaxSwayRotationAngle),
				Mathf.Clamp(-look.x * p.SwayRotationAmount, -p.MaxSwayRotationAngle, p.MaxSwayRotationAngle));

			// экспоненциальный коэффициент сглаживания — не зависит от FPS, в отличие от плоского Lerp(a, b, speed * dt)
			float smoothT = 1f - Mathf.Exp(-p.SwaySmoothing * deltaTime);
			_swayPosition = Vector3.Lerp(_swayPosition, targetPosition, smoothT);
			_swayRotation = Quaternion.Slerp(_swayRotation, Quaternion.Euler(targetRotationEuler), smoothT);

			rotation = _swayRotation;
			return _swayPosition;
		}

		// ------------------------------------------------------------------
		// Bobbing: фигура Лиссажу вместо синусоиды — частота по X вдвое меньше частоты по Y, поэтому
		// траектория рисует "восьмёрку", а не простой эллипс. Плюс лёгкий наклон по Z в такт шагам.
		// Частота и амплитуда домножаются на коэффициенты состояния игрока (спринт/присед/прицел).
		// ------------------------------------------------------------------
		private Vector3 UpdateBob(FirstPersonController movement, float aimBlend, float deltaTime, out Quaternion rotation)
		{
			WeaponAnimationProfileSO p = Profile;

			float speed = movement != null ? movement.CurrentSpeed : 0f;
			bool isMoving = movement != null && movement.IsWalkingGrounded && speed > p.MinMoveSpeedForBob;

			float stateMultiplier = 1f;
			if (movement != null)
			{
				// присед и спринт взаимоисключающие способы движения — приоритет тот же, что и в
				// FirstPersonController.IsSprinting (спринт в приседе физически невозможен)
				if (movement.IsCrouching) stateMultiplier *= p.CrouchMultiplier;
				else if (movement.IsSprinting) stateMultiplier *= p.SprintMultiplier;
			}

			// прицел гасит bob независимо от способа передвижения — линейно вместе с самим aimBlend,
			// а не резким переключением, чтобы вход/выход из прицела не дёргал покачивание
			stateMultiplier = Mathf.Lerp(stateMultiplier, stateMultiplier * p.AimMultiplier, aimBlend);

			// Состояние переключается за один кадр (спринт вкл/выкл — в том числе сам по себе, при стрейфе на бегу:
			// IsSprinting требует движения вперёд), а множитель меняет и частоту, и амплитуду в 1.5–2 раза. Без сглаживания
			// амплитуда прыгала бы скачком прямо посреди шага. Сглаживаем экспоненциально (не зависит от FPS)
			float stateT = 1f - Mathf.Exp(-p.BobStateSmoothing * deltaTime);
			_bobStateMultiplier = Mathf.Lerp(_bobStateMultiplier, stateMultiplier, stateT);

			float targetBlend = isMoving ? 1f : 0f;
			_bobBlend = Mathf.MoveTowards(_bobBlend, targetBlend, deltaTime * p.BobBlendSpeed);

			if (_bobBlend <= 0f)
			{
				if (!isMoving) _bobPhase = 0f; // следующий цикл начнётся чисто с нуля, а не с середины фигуры
				rotation = Quaternion.identity;
				return Vector3.zero;
			}

			_bobPhase += deltaTime * p.BobFrequency * _bobStateMultiplier;
			float phaseRadians = _bobPhase * Mathf.PI * 2f;

			// сама фигура Лиссажу: X на половинной частоте относительно Y. Pitch (кивок) идёт на той же
			// частоте, что и Y — по одному кивку на каждый шаг, ровно как реальный вертикальный удар ноги
			// о землю; Roll — на половинной частоте, как и боковое X-смещение (один крен на пару шагов)
			float x = Mathf.Sin(phaseRadians * 0.5f) * p.BobAmplitude.x;
			float y = Mathf.Sin(phaseRadians) * p.BobAmplitude.y;
			float roll = Mathf.Sin(phaseRadians * 0.5f) * p.BobRollAmount;
			float pitch = Mathf.Sin(phaseRadians) * p.BobPitchAmount;

			// нарастание/спад по плавной кривой (SmoothStep), а не линейно: покачивание мягко трогается и мягко
			// затихает, без рывка в начале и резкой остановки в конце
			float amount = Mathf.SmoothStep(0f, 1f, _bobBlend) * _bobStateMultiplier;
			rotation = Quaternion.Euler(pitch * amount, 0f, roll * amount);
			return new Vector3(x, y, 0f) * amount;
		}

		// ------------------------------------------------------------------
		// Impact Spring: затухающий гармонический осциллятор (Damped Spring) отдельно для позиции и
		// поворота. AddImpulse — единственная точка входа для толчков (прыжок, приземление, в будущем —
		// например, отдача или взрыв рядом), сама пружина всегда сама возвращается к нулю.
		// ------------------------------------------------------------------
		private Vector3 UpdateSpring(float deltaTime, out Quaternion rotation)
		{
			WeaponAnimationProfileSO p = Profile;

			// у позиции (метры) и поворота (градусы) разный масштаб единиц, поэтому и разные
			// stiffness/damping — общая жёсткая пружина, откалиброванная под метры, гасила бы
			// поворот почти до нуля даже при заметном позиционном толчке
			IntegrateSpring(ref _springPosition, ref _springPositionVelocity, p.PositionSpringStiffness, p.PositionSpringDamping, deltaTime);
			IntegrateSpring(ref _springRotationEuler, ref _springRotationVelocity, p.RotationSpringStiffness, p.RotationSpringDamping, deltaTime);

			rotation = Quaternion.Euler(_springRotationEuler);
			return _springPosition;
		}

		// один шаг полуявного (semi-implicit) метода Эйлера для F = -stiffness*x - damping*v —
		// классическая затухающая пружина: жёсткость тянет значение к нулю, затухание гасит колебания
		private static void IntegrateSpring(ref Vector3 value, ref Vector3 velocity, float stiffness, float damping, float deltaTime)
		{
			Vector3 acceleration = -stiffness * value - damping * velocity;
			velocity += acceleration * deltaTime;
			value += velocity * deltaTime;
		}

		// ------------------------------------------------------------------
		// Movement Inertia: объект как груз на пружине, привязанной к телу игрока. На старте отстаёт и наклоняется
		// (anticipation), при остановке по инерции проскакивает вперёд и затухает (overlap). Стрейф — то же вбок, с креном.
		// Расчёт общий с камерой — см. StarterAssets.MovementInertia
		// ------------------------------------------------------------------
		private Vector3 UpdateInertia(FirstPersonController movement, float aimBlend, float deltaTime, out Quaternion rotation)
		{
			// в прицеле эффект гасится — линейно вместе с самим aimBlend
			float multiplier = Mathf.Lerp(1f, Profile.InertiaAimMultiplier, aimBlend);
			_inertia.Update(movement, Profile.InertiaSettings, multiplier, deltaTime, out Vector3 position, out rotation);
			return position;
		}

		// толчок по позиции (в осях объекта-владельца) — часть импульса дополнительно передаётся в поворот
		// (крен от толчка), см. ImpulseToRotationCoupling
		public void AddImpulse(Vector3 impulse)
		{
			if (Profile == null) return;

			_springPositionVelocity += impulse;
			_springRotationVelocity += new Vector3(impulse.y, 0f, impulse.x) * Profile.ImpulseToRotationCoupling;
		}

		// ------------------------------------------------------------------
		// Прыжок/приземление — по готовым событиям FirstPersonController (JustLanded/LandingSpeed для приземления;
		// переход устойчивой земли true→false — для момента отрыва при прыжке)
		// ------------------------------------------------------------------
		private void DetectJumpAndLanding(FirstPersonController movement)
		{
			if (movement == null) return;

			bool grounded = movement.IsGroundedStable;
			if (!_groundStateKnown)
			{
				_wasGrounded = grounded;
				_groundStateKnown = true;
				return;
			}

			WeaponAnimationProfileSO p = Profile;

			if (movement.JustLanded)
			{
				// чем сильнее скорость падения, тем тяжелее объект "проседает" при приземлении
				float strength = Mathf.Min(movement.LandingSpeed * p.LandingImpulseMultiplier, p.MaxImpulseStrength);
				AddImpulse(Vector3.down * strength);
			}

			// устойчивая земля: при прыжке false сразу, а микроотрыв на краю ступени импульса "отрыва" не даёт
			if (_wasGrounded && !grounded)
			{
				// оторвались от земли — фиксированный импульс вниз, аналог проседания веса при взлёте,
				// без привязки к скорости (в отличие от приземления, тут её негде взять заранее)
				AddImpulse(Vector3.down * Mathf.Min(p.JumpImpulseStrength, p.MaxImpulseStrength));
			}
			_wasGrounded = grounded;
		}
	}
}
