using StarterAssets;
using UnityEngine;
using Weapons;

namespace Player
{
	// Процедурное покачивание любого объекта у камеры — фонаря и всего, что "держится" в руках без своей модели:
	// отставание от поворота мышью, покачивание в такт шагам, толчки при прыжке и приземлении, инерция при старте
	// и остановке. Тот же расчёт, что у оружия (Weapons.ProceduralMotion), и тот же тип профиля, но свой ассет —
	// например, у луча фонаря работает в основном поворот, смещение почти не видно.
	//
	// Вешается на сам объект (Flashlight). Его поза в префабе — поза покоя: покачивание каждый кадр ставится поверх
	// неё заново, без накопления. Двигать этот объект чем-то ещё не нужно — поза покоя запоминается один раз в Awake
	public class ProceduralMotionAnimator : MonoBehaviour
	{
		[Tooltip("Профиль покачивания. Можно свой ассет (Create → Weapons → Weapon Animation Profile), " +
			"не обязательно как у оружия. Пусто — объект стоит неподвижно в позе покоя")]
		[SerializeField] private WeaponAnimationProfileSO profile;

		[Header("Ссылки")]
		[Tooltip("Если не задано — берётся StarterAssetsInputs с родительских объектов (обычно с игрока)")]
		[SerializeField] private StarterAssetsInputs input;
		[Tooltip("Если не задано — берётся FirstPersonController с родительских объектов")]
		[SerializeField] private FirstPersonController firstPersonController;
		[Tooltip("Необязательно: в прицеле покачивание гасится так же, как у оружия (множители Aim в профиле). " +
			"Если не задано — ищется WeaponController у игрока; не нашёлся — прицел не учитывается")]
		[SerializeField] private WeaponController weaponController;

		private readonly ProceduralMotion _motion = new ProceduralMotion();
		private Vector3 _restLocalPosition;
		private Quaternion _restLocalRotation;

		private void Awake()
		{
			_restLocalPosition = transform.localPosition;
			_restLocalRotation = transform.localRotation;
		}

		private void Start()
		{
			if (input == null) input = GetComponentInParent<StarterAssetsInputs>();
			if (firstPersonController == null) firstPersonController = GetComponentInParent<FirstPersonController>();
			if (weaponController == null && firstPersonController != null)
				weaponController = firstPersonController.GetComponentInChildren<WeaponController>(true);
		}

		private void OnDisable()
		{
			// выключили — объект возвращается в позу покоя, а не застывает посреди качания
			transform.localPosition = _restLocalPosition;
			transform.localRotation = _restLocalRotation;
		}

		private void LateUpdate()
		{
			_motion.Profile = profile;

			Vector2 look = input != null ? input.look : Vector2.zero;
			float aimBlend = weaponController != null ? weaponController.AimBlend : 0f;
			_motion.Update(firstPersonController, look, aimBlend, Time.deltaTime, out Vector3 position, out Quaternion rotation);

			// смещение — в осях родителя (камеры), как у оружия; поворот — вокруг самого объекта
			transform.localPosition = _restLocalPosition + position;
			transform.localRotation = _restLocalRotation * rotation;
		}

		// толчок извне (взрыв рядом, удар) — в осях родителя, как у оружия (ProceduralWeaponAnimation.AddImpactImpulse)
		public void AddImpactImpulse(Vector3 impulse)
		{
			_motion.AddImpulse(impulse);
		}
	}
}
