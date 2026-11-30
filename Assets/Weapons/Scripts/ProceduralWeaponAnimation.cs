using StarterAssets;
using UnityEngine;

namespace Weapons
{
	// Процедурная анимация того, что в руках (оружие или предмет действия — аптечка): sway, bobbing, толчки, инерция.
	// Сам расчёт — общий ProceduralMotion (им же качается фонарь, см. Player.ProceduralMotionAnimator), числа — из
	// AnimationProfile того, что сейчас в руках (WeaponAnimationProfileSO).
	//
	// Двигает и вращает WeaponController.VisualRoot — pivot, который WeaponController каждый кадр
	// (в Update, раньше LateUpdate) ставит в HandPosition/AimPosition текущего оружия. К моменту, когда
	// этот компонент читает VisualRoot.localPosition/localRotation, они уже "чистая база" этого кадра —
	// поэтому покачивание ложится поверх аддитивно, без перезаписей и накопления ошибки.
	[RequireComponent(typeof(WeaponController))]
	public class ProceduralWeaponAnimation : MonoBehaviour
	{
		[Header("Ссылки")]
		[Tooltip("Если не задано — берётся StarterAssetsInputs с родительских объектов (обычно с игрока)")]
		[SerializeField] private StarterAssetsInputs input;
		[Tooltip("Если не задано — берётся FirstPersonController с родительских объектов")]
		[SerializeField] private FirstPersonController firstPersonController;

		private WeaponController _weaponController;
		private Transform _visualRoot;
		private readonly ProceduralMotion _motion = new ProceduralMotion();

		private void Awake()
		{
			_weaponController = GetComponent<WeaponController>();
		}

		private void Start()
		{
			if (input == null) input = GetComponentInParent<StarterAssetsInputs>();
			if (firstPersonController == null) firstPersonController = GetComponentInParent<FirstPersonController>();
			_visualRoot = _weaponController.VisualRoot;
		}

		private void LateUpdate()
		{
			// профиль того, что реально в руках: оружия или предмета (аптечка)
			IViewModelSource shown = _weaponController.CurrentViewModel;
			_motion.Profile = shown != null ? shown.AnimationProfile : null;
			if (_motion.Profile == null || _visualRoot == null) return;

			Vector2 look = input != null ? input.look : Vector2.zero;
			_motion.Update(firstPersonController, look, _weaponController.AimBlend, Time.deltaTime,
				out Vector3 position, out Quaternion rotation);

			_visualRoot.localPosition += position;
			_visualRoot.localRotation *= rotation;
		}

		// публичный вход для физических толчков по позиции (в локальных координатах VisualRoot) —
		// часть импульса дополнительно передаётся в поворот (крен от толчка)
		public void AddImpactImpulse(Vector3 impulse)
		{
			_motion.AddImpulse(impulse);
		}
	}
}
