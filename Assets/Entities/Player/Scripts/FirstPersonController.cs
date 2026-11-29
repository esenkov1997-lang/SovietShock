using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace StarterAssets
{
	[RequireComponent(typeof(CharacterController))]
#if ENABLE_INPUT_SYSTEM
	[RequireComponent(typeof(PlayerInput))]
#endif
	public class FirstPersonController : MonoBehaviour
	{
		[Header("Player")]
		[Tooltip("Move speed of the character in m/s")]
		public float MoveSpeed = 4.0f;
		[Tooltip("Sprint speed of the character in m/s")]
		public float SprintSpeed = 6.0f;
		[Tooltip("Rotation speed of the character")]
		public float RotationSpeed = 1.0f;

		[Header("Movement Feel")]
		[Tooltip("Плавность разгона, сек. Скорость меняется по S-кривой (SmoothDamp): ускорение плавно нарастает с нуля и плавно " +
			"спадает у целевой скорости — без острых углов, которые камера, покачивание и инерция оружия ощущают как рывок. " +
			"~95% скорости набирается примерно за 2.4 × это значение. Обычно 0.06–0.15")]
		public float AccelerationTime = 0.1f;
		[Tooltip("Плавность торможения (в том числе до полной остановки), сек — так же, как Acceleration Time")]
		public float DecelerationTime = 0.08f;
		[Range(0f, 1f)]
		[Tooltip("Насколько управляемо движение в воздухе: разгон и торможение там во столько раз медленнее. Keep this low so jumps carry " +
			"momentum instead of being steerable like on the ground; 0 = no air control at all")]
		public float AirControl = 0.1f;

		[Space(10)]
		[Tooltip("The height the player can jump")]
		public float JumpHeight = 1.2f;
		[Tooltip("The character uses its own gravity value. The engine default is -9.81f")]
		public float Gravity = -15.0f;

		[Space(10)]
		[Tooltip("Time required to pass before being able to jump again. Set to 0f to instantly jump again")]
		public float JumpTimeout = 0.1f;
		[Tooltip("Time required to pass before entering the fall state. Useful for walking down stairs")]
		public float FallTimeout = 0.15f;

		[Header("Crouch")]
		[Tooltip("Move speed of the character while crouched, in m/s")]
		public float CrouchSpeed = 2.0f;
		[Tooltip("Height of the CharacterController while crouched, in m")]
		public float CrouchHeight = 1.0f;
		[Tooltip("How fast the character transitions between standing and crouching height")]
		public float CrouchTransitionSpeed = 8.0f;

		[Header("Step Offset")]
		[Tooltip("Высота ступеньки, на которую игрок шагает сам, стоя, м. Задаётся здесь, а не в CharacterController: " +
			"контроллер получает её от этого компонента")]
		public float StandingStepOffset = 0.5f;
		[Tooltip("То же в приседе, м. CharacterController, шагая, сначала поднимает капсулу на Step Offset — в низком проходе " +
			"(вентшахта, лаз) этот подъём упирается в потолок, и игрок спотыкается на входе. Проход должен быть не ниже " +
			"Crouch Height + Crouch Step Offset + 2 × Skin Width. Пока капсула приседает/встаёт, шаг плавно меняется вместе с высотой")]
		public float CrouchStepOffset = 0.2f;

		[Header("Player Grounded")]
		[Tooltip("If the character is grounded or not. Not part of the CharacterController built in grounded check")]
		public bool Grounded = true;
		[Tooltip("Useful for rough ground")]
		public float GroundedOffset = -0.14f;
		[Tooltip("The radius of the grounded check. Should match the radius of the CharacterController")]
		public float GroundedRadius = 0.4f;
		[Tooltip("What layers the character uses as ground")]
		public LayerMask GroundLayers;
		[Tooltip("Max gap below the controller that gets snapped shut every frame while grounded (stairs, downhill slopes). Without this, gravity alone only pulls the controller down a tiny amount per frame, so walking off a stair tread leaves it briefly airborne until the next tread catches it — Grounded flickers false/true once per step, which then reads as a real landing to anything watching JustLanded (e.g. weapon-bob impact springs). Should be at least as tall as your steepest stair riser")]
		public float StepDownDistance = 0.3f;
		[Tooltip("Сколько секунд игрок должен провести в воздухе, чтобы это считалось полётом для эффектов: приземления " +
			"(звук, импульс оружия), остановки шагов и покачивания. Короче — микроотрыв (край ступени, кочка), эффекты его " +
			"не замечают. После прыжка полёт засчитывается сразу, без задержки")]
		public float LandingMinAirTime = 0.15f;

		[Header("Slope Slide")]
		[Tooltip("Скольжение по поверхностям с компонентом Movement.SlideSurface (как скользить — в его ассете настроек). " +
			"Выключи, чтобы игрок ходил по таким поверхностям как по обычному полу")]
		public bool SlideEnabled = true;
		[Tooltip("Отладка: писать в консоль, на чём стоит игрок (объект, угол склона, есть ли SlideSurface) при каждой смене " +
			"опоры или начала/конца скольжения. В сцене (капсула выделена) луч нормали опоры: зелёный — скользит, жёлтый — " +
			"поверхность скользкая, но положе Min Angle, серый — обычный пол")]
		public bool SlideDebug;

		[Header("Cinemachine")]
		[Tooltip("The follow target set in the Cinemachine Virtual Camera that the camera will follow")]
		public GameObject CinemachineCameraTarget;
		[Tooltip("How far in degrees can you move the camera up")]
		public float TopClamp = 90.0f;
		[Tooltip("How far in degrees can you move the camera down")]
		public float BottomClamp = -90.0f;

		// cinemachine
		private float _cinemachineTargetPitch;

		// player
		// persists across frames (rather than being derived fresh from input each frame) so that ground
		// acceleration/deceleration and reduced air control both work: it's the character's actual
		// carried momentum, not just "whatever the input currently says"
		private Vector3 _horizontalVelocity;
		// текущее "ускорение" SmoothDamp (его внутреннее состояние) — см. Move
		private Vector3 _horizontalAcceleration;
		private float _rotationVelocity;
		private float _verticalVelocity;
		private float _terminalVelocity = 53.0f;

		// timeout deltatime
		private float _jumpTimeoutDelta;
		private float _fallTimeoutDelta;

		// сколько секунд подряд нет земли под ногами, и был ли этот полёт начат прыжком — см. IsGroundedStable/JustLanded
		private float _airTime;
		private bool _airborneFromJump;

		// crouch
		private bool _isCrouching;
		private bool _crouchButtonLatch;
		private bool _jumpButtonLatch;
		private float _standingHeight;
		private Vector3 _standingCenter;
		private float _standingCameraTargetY;
		private float _standingFeetOffset;

		// read by add-on components (e.g. LedgeMantle, CameraHeadBob) that need to know movement state
		// without owning or duplicating it themselves
		public bool IsCrouching => _isCrouching;
		public float CurrentSpeed => _horizontalVelocity.magnitude;
		// true only when sprint is actually in effect on movement speed — Move()'s targetSpeed ternary
		// already gives crouch priority over sprint, so this must exclude crouch too, or a consumer
		// (e.g. CameraHeadBob) would see "sprinting" while the character is actually moving at CrouchSpeed
		public bool IsSprinting => !_isCrouching && !SprintBlocked && !_isSliding && Grounded && _input.sprint && _input.move.y > 0.1f;
		// игрок скользит по склону (Movement.SlideSurface): на земле, но не идёт — шаги, покачивание камеры и оружия
		// в это время молчат. CurrentSlide — настройки поверхности, по которой скользит (null, если не скользит)
		public bool IsSliding => _isSliding;
		public Movement.SlideSurfaceSettings CurrentSlide => _isSliding ? _slideSettings : null;
		// "идёт ногами": на земле для эффектов и не скользит — для шагов, покачивания, шума шагов
		public bool IsWalkingGrounded => IsGroundedStable && !_isSliding;
		// бег запрещён (например, пока игрок лечится — Player.PlayerHealing): ходить можно, Shift игнорируется
		public bool SprintBlocked;
		// true for exactly the one Update() where the character touches down after a REAL flight — a jump, or at least
		// LandingMinAirTime in the air — so a consumer (landing sound, weapon impact spring) can react to touchdown
		// without polling Grounded itself, and isn't spammed by every stair-edge micro-hop
		public bool JustLanded { get; private set; }
		// "на земле" для эффектов (шаги, покачивание камеры и оружия, разброс прицела, шум): как Grounded, но короткая
		// потеря земли (меньше LandingMinAirTime — край ступени, кочка) полётом не считается. После прыжка — сразу false.
		// Для физики и правил (можно ли прыгнуть и т.п.) по-прежнему Grounded
		public bool IsGroundedStable => !_airborneFromJump && (Grounded || _airTime < LandingMinAirTime);
		// downward speed at the moment JustLanded became true, e.g. to scale a landing sound by fall height
		public float LandingSpeed { get; private set; }
		public void ClearVerticalVelocity() => _verticalVelocity = 0f;

		// additive camera offsets, applied on top of the mouse-look pitch and crouch height every frame —
		// lets add-on components (LedgeMantle's climb tilt, hand-animated weapon camera bones, etc.)
		// contribute to the camera without fighting CameraRotation() for ownership of the Transform
		public float ExtraPitchOffset;
		// мышь не крутит камеру (например, на время подъёма по клипу — взгляд целиком из анимации, см. LedgeMantle)
		public bool LookInputBlocked;
		// крен камеры (вокруг направления взгляда), градусы — например, наклон головы в такт шагам (CameraHeadBob).
		// Отдельное поле: ExtraRotationOffset каждый кадр перезаписывает WeaponCameraAnchor
		public float ExtraRollOffset;
		public Vector3 ExtraPositionOffset;
		public Quaternion ExtraRotationOffset = Quaternion.identity;
		// how far the camera is lowered on top of the normal crouch height, in metres (LedgeMantle drops it
		// while vaulting through a window). Separate from ExtraPositionOffset because CameraHeadBob and
		// WeaponCameraAnchor overwrite/accumulate that one every frame
		public float ExtraCameraDrop;
		// camera motion taken from an animation clip (Player.MantleArmsAnimation — the camera bone of the mantle clip),
		// in the camera's own axes. Separate fields because WeaponCameraAnchor overwrites ExtraRotationOffset every frame
		public Vector3 AnimatedCameraPositionOffset;
		public Quaternion AnimatedCameraRotationOffset = Quaternion.identity;
		// инерция камеры (CameraInertia): смещение в осях игрока (как ExtraPositionOffset) и поворот в осях камеры.
		// Отдельные поля — остальные каждый кадр пишут другие компоненты
		public Vector3 InertiaCameraPositionOffset;
		public Quaternion InertiaCameraRotationOffset = Quaternion.identity;

		// full standing capsule height (captured at Awake) — e.g. for LedgeMantle to know how much a
		// crouch-height pass lowers the camera
		public float StandingHeight => _standingHeight;

		// recoil uses these instead of Extra*Offset: a kick/drift is a *permanent* change to where the
		// player is aiming (same as normal mouse look), not a transient visual effect that resets itself —
		// so it reuses the exact same mechanism mouse look already uses (_cinemachineTargetPitch / transform.Rotate)
		public void AddPitchKick(float degrees) => _cinemachineTargetPitch = ClampAngle(_cinemachineTargetPitch + degrees, BottomClamp, TopClamp);
		public void AddYaw(float degrees) => transform.Rotate(Vector3.up * degrees);

		// used by external scripts that take over the character for a while (e.g. Interactables.PlayerCameraFocus
		// moving the player to a lever) — after handing control back, mouse look must continue from the new
		// pitch, and the momentum carried from before the takeover must not push the character off its new spot
		public float CameraPitch
		{
			get => _cinemachineTargetPitch;
			set => _cinemachineTargetPitch = ClampAngle(value, BottomClamp, TopClamp);
		}
		// горизонтальная скорость игрока — например, LedgeMantle берёт из неё скорость разбега перед перелезанием
		// и возвращает её после приземления, чтобы бег продолжался без остановки
		public Vector3 HorizontalVelocity => _horizontalVelocity;
		// вертикальная скорость из физики игрока (прыжок, падение; на земле постоянная, в том числе на лестнице — прилипание
		// к ступеням её не трогает) и высота камеры над ногами без эффектов (меняется при приседании) — например, для
		// инерции оружия при прыжке, приземлении и приседании
		// На земле — ноль: физика держит там постоянные ~-2 м/с, чтобы прижимать контроллер к полу, но это не реальное
		// движение. Иначе любая смена этого значения (подъём на уступ обнуляет скорость в конце, а контроллер на следующем
		// кадре снова ставит -2) выглядела бы для эффектов как резкий толчок — камера и оружие "кивали" бы
		public float VerticalVelocity => Grounded && _verticalVelocity <= 0f ? 0f : _verticalVelocity;
		public float CameraBaseHeight => _cameraBaseLocalPosition.y;
		public void SetHorizontalVelocity(Vector3 velocity)
		{
			_horizontalVelocity = new Vector3(velocity.x, 0f, velocity.z);
			_horizontalAcceleration = Vector3.zero;
		}

		public void StopMotion()
		{
			_horizontalVelocity = Vector3.zero;
			_horizontalAcceleration = Vector3.zero;
			_verticalVelocity = 0f;
		}

		// while disabled (e.g. PlayerCameraFocus takes over for a terminal) Update() doesn't run, so
		// CurrentSpeed/JustLanded would stay frozen at their last values — and every add-on reading them
		// (FootstepPlayer, CameraHeadBob, ProceduralWeaponAnimation) would keep "walking" in place
		private void OnDisable()
		{
			_horizontalVelocity = Vector3.zero;
			_horizontalAcceleration = Vector3.zero;
			JustLanded = false;
			_airTime = 0f;
			_airborneFromJump = false;
			_isSliding = false;
			_slideExitTimer = 0f;
		}

		// base local position (X/Z from the original prefab setup, Y adjusted for crouch) — set at Start
		// and by ApplyCrouchHeight(), actually written to the Transform once, together, in CameraRotation()
		private Vector3 _cameraBaseLocalPosition;

		// optional add-on component — mantle lives entirely in its own script, see LedgeMantle.cs
		private LedgeMantle _ledgeMantle;

		// last wall normal CharacterController.Move hit this frame (floor/ceiling hits excluded) — used to
		// project next frame's move onto the wall plane so the player slides along it instead of sticking
		// when pressing diagonally into it
		private bool _touchingWall;
		private Vector3 _wallNormal;

		// скольжение по склону — см. UpdateSlide. _slideSettings остаётся от последнего склона и после схода с него:
		// по нему считается инерция выхода (_slideExitTimer)
		private bool _isSliding;
		private Movement.SlideSurfaceSettings _slideSettings;
		private Vector3 _slideNormal;
		private float _slideExitTimer;

		// опора под ногами из контактов CharacterController за прошлое движение (OnControllerColliderHit) — самая
		// нижняя точка касания. Берётся оттуда, а не отдельной пробой: см. SlopeSlide.GetFaceNormal
		private bool _hasGroundContact;
		private Collider _groundContactCollider;
		private Vector3 _groundContactPoint;
		private Vector3 _groundContactNormal;
		// пока идёт движение (MoveController), контакты собираются в эти поля, а в конце переносятся в _groundContact*
		private bool _collectingGround;
		private Collider _collectCollider;
		private Vector3 _collectPoint;
		private Vector3 _collectNormal;

#if ENABLE_INPUT_SYSTEM
		private PlayerInput _playerInput;
#endif
		private CharacterController _controller;
		private StarterAssetsInputs _input;
		private GameObject _mainCamera;

		private bool IsCurrentDeviceMouse
		{
			get
			{
				#if ENABLE_INPUT_SYSTEM
				return _playerInput.currentControlScheme == "KeyboardMouse";
				#else
				return false;
				#endif
			}
		}

		private void Awake()
		{
			// get a reference to our main camera
			if (_mainCamera == null)
			{
				_mainCamera = GameObject.FindGameObjectWithTag("MainCamera");
			}
		}

		private void Start()
		{
			_controller = GetComponent<CharacterController>();
			_input = GetComponent<StarterAssetsInputs>();
#if ENABLE_INPUT_SYSTEM
			_playerInput = GetComponent<PlayerInput>();
#else
			Debug.LogError( "Starter Assets package is missing dependencies. Please use Tools/Starter Assets/Reinstall Dependencies to fix it");
#endif

			// reset our timeouts on start
			_jumpTimeoutDelta = JumpTimeout;
			_fallTimeoutDelta = FallTimeout;

			// remember the standing dimensions so crouch can lerp back to them
			_standingHeight = _controller.height;
			_standingCenter = _controller.center;
			_standingFeetOffset = _standingCenter.y - _standingHeight * 0.5f;
			if (CinemachineCameraTarget != null)
			{
				_cameraBaseLocalPosition = CinemachineCameraTarget.transform.localPosition;
				_standingCameraTargetY = _cameraBaseLocalPosition.y;
			}

			_ledgeMantle = GetComponent<LedgeMantle>(); // optional — fine if this component isn't present
		}

		private void Update()
		{
			// the ledge-climb coroutine drives transform.position directly, skip everything else while it runs
			if (_ledgeMantle != null && _ledgeMantle.IsClimbing) return;

			bool freshJumpPress = UpdateCrouchState();

			if (freshJumpPress && !_isCrouching && _ledgeMantle != null && _ledgeMantle.TryMantle())
			{
				_input.jump = false; // consumed by the climb, don't also jump this frame
				return;
			}

			JumpAndGravity();
			GroundedCheck();
			ApplyCrouchHeight();
			Move();
		}

		private void LateUpdate()
		{
			CameraRotation();
		}

		private void GroundedCheck()
		{
			// set sphere position, with offset
			Vector3 spherePosition = new Vector3(transform.position.x, transform.position.y - GroundedOffset, transform.position.z);
			bool wasGrounded = Grounded;
			Grounded = Physics.CheckSphere(spherePosition, GroundedRadius, GroundLayers, QueryTriggerInteraction.Ignore);

			if (!Grounded)
			{
				JustLanded = false;
				_airTime += Time.deltaTime;
				return;
			}

			// _verticalVelocity is still the real impact speed here: JumpAndGravity() (earlier this same
			// Update) only zeroes it once Grounded is already true, i.e. starting next frame — so this is
			// the one place that can capture the speed the character actually landed at.
			// Приземлением считается только касание после настоящего полёта — прыжка или LandingMinAirTime в воздухе
			JustLanded = !wasGrounded && (_airborneFromJump || _airTime >= LandingMinAirTime);
			if (JustLanded) LandingSpeed = Mathf.Max(0f, -_verticalVelocity);

			_airTime = 0f;
			// прыжок закончен, когда под ногами земля и игрок уже не поднимается (обычное приземление или упёрся
			// головой в потолок сразу после отрыва). Пока поднимается — сфера проверки ещё может касаться пола
			if (_verticalVelocity <= 0f) _airborneFromJump = false;
		}

		private void CameraRotation()
		{
			// пропускаем накопление только когда мышь реально не двигалась (ровно ноль), а не по маленькому
			// порогу — иначе медленное движение мышью частично "проглатывается" и камера будто подвисает
			if (_input.look != Vector2.zero && !LookInputBlocked)
			{
				//Don't multiply mouse input by Time.deltaTime
				float deltaTimeMultiplier = IsCurrentDeviceMouse ? 1.0f : Time.deltaTime;

				_cinemachineTargetPitch += _input.look.y * RotationSpeed * deltaTimeMultiplier;
				_rotationVelocity = _input.look.x * RotationSpeed * deltaTimeMultiplier;

				// clamp our pitch rotation
				_cinemachineTargetPitch = ClampAngle(_cinemachineTargetPitch, BottomClamp, TopClamp);

				// rotate the player left and right
				transform.Rotate(Vector3.up * _rotationVelocity);
			}

			// applied every frame (not just when the mouse moves), so add-on effects like LedgeMantle's
			// camera tilt or a hand-animated weapon camera bone still show up even if the player isn't
			// currently moving the mouse. Position and rotation are each written exactly once, here,
			// combining every contributor — nothing else should touch CinemachineCameraTarget's transform
			Quaternion lookRotation = Quaternion.Euler(_cinemachineTargetPitch + ExtraPitchOffset, 0.0f, ExtraRollOffset) * ExtraRotationOffset;
			CinemachineCameraTarget.transform.localPosition =
				_cameraBaseLocalPosition + ExtraPositionOffset + Vector3.down * ExtraCameraDrop
				+ lookRotation * AnimatedCameraPositionOffset + InertiaCameraPositionOffset;
			CinemachineCameraTarget.transform.localRotation = lookRotation * AnimatedCameraRotationOffset * InertiaCameraRotationOffset;
		}

		// returns true if jump was freshly pressed this frame and wasn't consumed to stand up from a crouch
		private bool UpdateCrouchState()
		{
			// crouch is a toggle: press to crouch, press Crouch or Jump again to stand back up
			bool rawJumpHeld = _input.jump;
			bool crouchPressed = _input.crouch && !_crouchButtonLatch;
			bool jumpPressed = rawJumpHeld && !_jumpButtonLatch;

			_crouchButtonLatch = _input.crouch;
			_jumpButtonLatch = rawJumpHeld;

			if (crouchPressed)
			{
				if (_isCrouching)
				{
					// only stand up if there's room above, otherwise stay crouched
					if (CanStandUp()) _isCrouching = false;
				}
				else
				{
					_isCrouching = true;
				}
			}
			else if (_isCrouching && jumpPressed && CanStandUp())
			{
				// space while crouched only stands you up, it doesn't also jump this frame
				_isCrouching = false;
				_input.jump = false;
				jumpPressed = false;
			}

			return jumpPressed;
		}

		// layers the character's CharacterController collides with, taken from the Physics layer collision matrix —
		// clearance checks use it so they agree with what actually blocks the character
		public int CollisionMask
		{
			get
			{
				int layer = gameObject.layer;
				int mask = 0;
				for (int other = 0; other < 32; other++)
				{
					if (!Physics.GetIgnoreLayerCollision(layer, other)) mask |= 1 << other;
				}
				return mask;
			}
		}

		private bool CanStandUp()
		{
			float radius = Mathf.Max(_controller.radius - _controller.skinWidth, 0.01f);
			float feetY = transform.position.y + _standingFeetOffset;

			// sweep a capsule from the character's current height up to full standing height
			Vector3 currentTop = transform.position;
			currentTop.y = feetY + _controller.height - radius + _controller.skinWidth;

			Vector3 standingTop = transform.position;
			standingTop.y = feetY + _standingHeight - radius;

			// only layers the character actually collides with (Physics layer matrix) — e.g. a carried item on the
			// IgnorePlayer layer must not block standing up — and ignore the character's own CharacterController collider
			Collider[] hits = Physics.OverlapCapsule(currentTop, standingTop, radius, CollisionMask, QueryTriggerInteraction.Ignore);
			foreach (Collider hit in hits)
			{
				if (hit != _controller) return false;
			}
			return true;
		}

		// full-body clearance check at an arbitrary feet position, ignoring the character's own collider.
		// public so add-on components (e.g. LedgeMantle checking a landing spot) can reuse it instead of
		// duplicating the same OverlapCapsule + self-exclusion logic
		public bool HasHeadroomAt(Vector3 feetPosition)
		{
			float radius = Mathf.Max(_controller.radius - _controller.skinWidth, 0.01f);

			Vector3 bottom = feetPosition;
			bottom.y += radius;
			Vector3 top = feetPosition;
			top.y += _standingHeight - radius;

			Collider[] hits = Physics.OverlapCapsule(bottom, top, radius, CollisionMask, QueryTriggerInteraction.Ignore);
			foreach (Collider hit in hits)
			{
				if (hit != _controller) return false;
			}
			return true;
		}

		private void ApplyCrouchHeight()
		{
			float targetHeight = _isCrouching ? CrouchHeight : _standingHeight;
			float newHeight = Mathf.MoveTowards(_controller.height, targetHeight, CrouchTransitionSpeed * Time.deltaTime);

			_controller.height = newHeight;
			_controller.center = new Vector3(_standingCenter.x, _standingCenter.y - (_standingHeight - newHeight) * 0.5f, _standingCenter.z);

			// шаг — между "стоя" и "в приседе" по тому, насколько капсула сейчас присела. Не выше самой капсулы:
			// CharacterController не принимает Step Offset больше своей высоты
			float crouchAmount = Mathf.Approximately(_standingHeight, CrouchHeight)
				? (_isCrouching ? 1f : 0f)
				: Mathf.InverseLerp(_standingHeight, CrouchHeight, newHeight);
			_controller.stepOffset = Mathf.Min(Mathf.Lerp(StandingStepOffset, CrouchStepOffset, crouchAmount), newHeight);

			// only updates the tracked base position — CameraRotation() is the single place that actually
			// writes to the Transform, combining this with ExtraPositionOffset
			_cameraBaseLocalPosition.y = _standingCameraTargetY - (_standingHeight - newHeight);
		}

		private void Move()
		{
			float targetSpeed = _isCrouching ? CrouchSpeed : (IsSprinting ? SprintSpeed : MoveSpeed);

			if (_input.move == Vector2.zero) targetSpeed = 0.0f;

			float inputMagnitude = _input.analogMovement ? _input.move.magnitude : 1f;

			// camera/body-relative wish direction from raw input
			Vector3 inputDirection = _input.move != Vector2.zero
				? (transform.right * _input.move.x + transform.forward * _input.move.y).normalized
				: Vector3.zero;

			Vector3 wishVelocity = inputDirection * (targetSpeed * inputMagnitude);

			UpdateSlide();
			LogSlideState();
			if (_isSliding)
			{
				// на скользкой поверхности скоростью управляет склон, а не ходьба: клавиши только рулят и тормозят
				_horizontalVelocity = Movement.SlopeSlide.Step(_horizontalVelocity, _slideNormal, inputDirection * inputMagnitude,
					_slideSettings, Gravity, Time.deltaTime);
				_horizontalAcceleration = Vector3.zero;
				_slideExitTimer = _slideSettings.ExitMomentumTime;
				MoveController(Movement.SlopeSlide.PlaneVerticalSpeed(_horizontalVelocity, _slideNormal));
				return;
			}

			// Скорость меняется по S-кривой (SmoothDamp — критически задемпфированная пружина): ускорение нарастает с нуля
			// и плавно спадает у цели. Раньше было линейно (MoveTowards): ускорение сразу полное при нажатии и сразу ноль
			// при наборе скорости — острые углы, которые камера и оружие ощущали как рывок на старте и остановке.
			// Разгон — AccelerationTime, торможение — DecelerationTime; в воздухе оба медленнее в 1/AirControl раз, чтобы
			// прыжок сохранял разгон, а не управлялся как на земле
			float smoothTime = wishVelocity.sqrMagnitude > _horizontalVelocity.sqrMagnitude ? AccelerationTime : DecelerationTime;
			// сразу после схода со склона — инерция: скорость гасится медленнее, игрок по инерции проезжает дальше
			if (_slideExitTimer > 0f)
			{
				_slideExitTimer -= Time.deltaTime;
				if (_slideSettings != null && wishVelocity.sqrMagnitude <= _horizontalVelocity.sqrMagnitude)
					smoothTime = Mathf.Max(smoothTime, _slideSettings.ExitDecelerationTime);
			}
			if (!Grounded) smoothTime = AirControl > 0f ? smoothTime / AirControl : float.PositiveInfinity;

			if (!float.IsPositiveInfinity(smoothTime))
			{
				_horizontalVelocity = Vector3.SmoothDamp(_horizontalVelocity, wishVelocity, ref _horizontalAcceleration,
					Mathf.Max(smoothTime, 0.0001f));
			}

			MoveController(0f);
		}

		// сам сдвиг контроллера + прилипание к земле (и для ходьбы, и для скольжения). extraVerticalSpeed — добавка
		// к вертикали (скольжение ведёт горизонтальную скорость по плоскости склона)
		private void MoveController(float extraVerticalSpeed)
		{
			// sliding along the wall instead of stalling: only redirect when actually moving into it
			// (dot < 0), otherwise a wall grazed earlier would keep deflecting velocity away from it.
			// Projecting the persisted velocity itself (not just this frame's displacement) keeps next
			// frame's acceleration baseline consistent with the slide, instead of snapping back to full
			// speed into the wall.
			if (_touchingWall && Vector3.Dot(_horizontalVelocity, _wallNormal) < 0f)
			{
				_horizontalVelocity = Vector3.ProjectOnPlane(_horizontalVelocity, _wallNormal);
				// и накопленное ускорение SmoothDamp — иначе оно продолжало бы "давить" в стену
				_horizontalAcceleration = Vector3.ProjectOnPlane(_horizontalAcceleration, _wallNormal);
			}
			_touchingWall = false; // re-set by OnControllerColliderHit below if still against a wall this move

			// контакты с опорой этого движения (включая прилипание к земле) — для скольжения в следующем кадре
			_collectingGround = false;
			_collectCollider = null;

			_controller.Move(_horizontalVelocity * Time.deltaTime + new Vector3(0.0f, _verticalVelocity + extraVerticalSpeed, 0.0f) * Time.deltaTime);

			// Grounded here still reflects the check from earlier this Update (before this Move ran) — only
			// snap while we were already on the ground and aren't actively rising from a jump; a real fall
			// off a ledge should stay a real fall, not get glued back down
			// и в первые мгновения после потери земли (край высокой ступени), но не после прыжка — прыжок не "приклеиваем"
			bool nearlyGrounded = Grounded || _airTime < LandingMinAirTime;
			if (nearlyGrounded && !_airborneFromJump && _verticalVelocity <= 0f) SnapToGround();

			_hasGroundContact = _collectCollider != null;
			_groundContactCollider = _collectCollider;
			_groundContactPoint = _collectPoint;
			_groundContactNormal = _collectNormal;
		}

		// Скользит ли игрок в этом кадре: стоит на земле (не в прыжке), опора из контактов прошлого движения помечена
		// SlideSurface, и наклон её грани не меньше MinAngle
		private void UpdateSlide()
		{
			_isSliding = false;
			if (!SlideEnabled || !Grounded || _airborneFromJump || _verticalVelocity > 0f) return;
			if (!_hasGroundContact || _groundContactCollider == null) return;
			if ((GroundLayers.value & (1 << _groundContactCollider.gameObject.layer)) == 0) return;

			Vector3 normal = Movement.SlopeSlide.GetFaceNormal(_groundContactCollider, _groundContactPoint, _groundContactNormal);
			_debugGroundNormal = normal;
			Movement.SlideSurfaceSettings settings = Movement.SlopeSlide.GetActiveSettings(_groundContactCollider, normal);
			if (settings == null) return;

			_isSliding = true;
			_slideSettings = settings;
			_slideNormal = normal;
		}

		private Collider _debugLastCollider;
		private bool _debugLastSliding;
		private Vector3 _debugGroundNormal = Vector3.up;

		private void LogSlideState()
		{
			if (!SlideDebug) return;
			Collider ground = _hasGroundContact ? _groundContactCollider : null;
			if (ground == _debugLastCollider && _isSliding == _debugLastSliding) return;
			_debugLastCollider = ground;
			_debugLastSliding = _isSliding;

			if (ground == null)
			{
				Debug.Log($"[Slide] нет опоры (Grounded={Grounded})", this);
				return;
			}
			Movement.SlideSurfaceSettings marked = Movement.SlideSurface.Find(ground);
			float angle = Vector3.Angle(_debugGroundNormal, Vector3.up);
			string surface = marked != null ? $"SlideSurface '{marked.name}', Min Angle {marked.MinAngle:0}" : "без SlideSurface";
			Debug.Log($"[Slide] опора '{ground.name}' (слой {LayerMask.LayerToName(ground.gameObject.layer)}), угол {angle:0.0}°, " +
				$"{surface} → скольжение {(_isSliding ? "ДА" : "нет")}", ground);
		}

		// Stair/slope descent assist (industry-standard "step down" snap — see StepDownDistance tooltip):
		// re-runs the same sphere check GroundedCheck() uses, but cast StepDownDistance further down. If it
		// finds ground just past where the sphere already sits, closes that exact gap in one extra Move()
		// call so the controller settles on the next tread the same frame it walked off the previous one,
		// instead of free-falling into it over the next frame or two.
		// Прилипание к земле на спуске (лестница, склон): если под ногами в пределах StepDownDistance есть пол —
		// опускаем капсулу на него в этом же кадре, а не ждём, пока её стянет гравитация. Иначе на каждой ступени
		// игрок по обычной физике "слетает" вперёд и падает на следующую — микрополёт, тряска оружия, лишние шаги.
		//
		// Проба стартует ВНУТРИ нижней части капсулы, чуть выше её низа: SphereCast не видит коллайдеры, которые
		// пересекает уже в стартовой точке, поэтому проба, начатая на уровне пола (как раньше — от точки проверки
		// Grounded), на краю ступени "не замечала" ни её, ни пол ниже, и прилипание не срабатывало вовсе.
		// Радиус — чуть меньше капсулы, чтобы не цеплять стены сбоку
		private void SnapToGround()
		{
			const float startLift = 0.05f;
			float probeRadius = Mathf.Max(_controller.radius - _controller.skinWidth, 0.05f);
			float bottomY = transform.position.y + _controller.center.y - _controller.height * 0.5f;
			Vector3 origin = new Vector3(transform.position.x, bottomY + probeRadius + startLift, transform.position.z);
			float maxDistance = startLift + _controller.skinWidth + StepDownDistance;

			if (!Physics.SphereCast(origin, probeRadius, Vector3.down, out RaycastHit hit, maxDistance, GroundLayers, QueryTriggerInteraction.Ignore))
			{
				return; // nothing within the allowed step-down range — a genuine drop-off, let gravity take over
			}

			// зазор между низом капсулы и полом; CharacterController сам остановится на поверхности (с Skin Width)
			float gap = hit.distance - startLift;
			if (gap > 0.001f) _controller.Move(Vector3.down * gap);
		}

		private void OnControllerColliderHit(ControllerColliderHit hit)
		{
			// ignore near-horizontal surfaces (floor/ceiling) — only walls should affect sliding
			if (Mathf.Abs(hit.normal.y) < 0.1f)
			{
				_touchingWall = true;
				_wallNormal = hit.normal;
			}
			else if (hit.normal.y > 0f && !hit.collider.isTrigger)
			{
				// опора (пол/склон): за движение может быть несколько касаний — берём самое нижнее, на нём и стоим
				if (!_collectingGround || hit.point.y < _collectPoint.y)
				{
					_collectingGround = true;
					_collectCollider = hit.collider;
					_collectPoint = hit.point;
					_collectNormal = hit.normal;
				}
			}
		}

		private void JumpAndGravity()
		{
			if (Grounded)
			{
				// reset the fall timeout timer
				_fallTimeoutDelta = FallTimeout;

				// stop our velocity dropping infinitely when grounded
				if (_verticalVelocity < 0.0f)
				{
					_verticalVelocity = -2f;
				}

				// Jump (disabled while crouched)
				// со скользкого склона — только если его настройки разрешают (_isSliding ещё с прошлого кадра)
				bool slideBlocksJump = _isSliding && _slideSettings != null && !_slideSettings.AllowJump;
				if (_input.jump && !_isCrouching && !slideBlocksJump && _jumpTimeoutDelta <= 0.0f)
				{
					// the square root of H * -2 * G = how much velocity needed to reach desired height
					_verticalVelocity = Mathf.Sqrt(JumpHeight * -2f * Gravity);
					// для эффектов полёт начинается сразу — без ожидания LandingMinAirTime
					_airborneFromJump = true;
				}

				// jump timeout
				if (_jumpTimeoutDelta >= 0.0f)
				{
					_jumpTimeoutDelta -= Time.deltaTime;
				}
			}
			else
			{
				// reset the jump timeout timer
				_jumpTimeoutDelta = JumpTimeout;

				// fall timeout
				if (_fallTimeoutDelta >= 0.0f)
				{
					_fallTimeoutDelta -= Time.deltaTime;
				}

				// if we are not grounded, do not jump
				_input.jump = false;
			}

			// apply gravity over time if under terminal (multiply by delta time twice to linearly speed up over time)
			if (_verticalVelocity < _terminalVelocity)
			{
				_verticalVelocity += Gravity * Time.deltaTime;
			}
		}

		private static float ClampAngle(float lfAngle, float lfMin, float lfMax)
		{
			if (lfAngle < -360f) lfAngle += 360f;
			if (lfAngle > 360f) lfAngle -= 360f;
			return Mathf.Clamp(lfAngle, lfMin, lfMax);
		}

		private void OnDrawGizmosSelected()
		{
			Color transparentGreen = new Color(0.0f, 1.0f, 0.0f, 0.35f);
			Color transparentRed = new Color(1.0f, 0.0f, 0.0f, 0.35f);

			if (Grounded) Gizmos.color = transparentGreen;
			else Gizmos.color = transparentRed;

			// when selected, draw a gizmo in the position of, and matching radius of, the grounded collider
			Gizmos.DrawSphere(new Vector3(transform.position.x, transform.position.y - GroundedOffset, transform.position.z), GroundedRadius);

			// опора для скольжения (только в игре): нормаль грани под ногами
			if (Application.isPlaying && _hasGroundContact && _groundContactCollider != null)
			{
				Movement.SlideSurfaceSettings marked = Movement.SlideSurface.Find(_groundContactCollider);
				Gizmos.color = _isSliding ? Color.green : (marked != null ? Color.yellow : Color.gray);
				Gizmos.DrawRay(_groundContactPoint, _debugGroundNormal);
				Gizmos.DrawWireSphere(_groundContactPoint, 0.05f);
			}
		}
	}
}