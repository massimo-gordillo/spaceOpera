using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

public class CameraManager : MonoBehaviour
{
    private Vector3 dragOrigin;
    private bool isDragging = false;
    private bool isMouseDownOnClickableObject = false;
    private float dragThreshold = 10f;

    public Vector2 gridMin;
    public Vector2 gridMax;

    //set in inspector
    public float boundaryOffset; 
    public float snapBackSpeed;
    public float softBoundaryPadding;
    public float snapBackRelaxFactor; 

    public bool isMenuDisplayed = false;
    public float menuWidth;
    private bool isSnappingBack = false;
    private Vector3 snapBackTarget;
    private Camera cam;
    public GameMaster gameMaster;

    private bool wasTouchingLastFrame = false;

    public Transform camTransform;
    public float followLerpSpeed = 5f;

    private Transform followTarget;
    private Coroutine activeMoveCoroutine;

    private void Awake()
    {
        if (camTransform != null)
        {
            cam = camTransform.GetComponent<Camera>();
            if (camTransform is RectTransform rectTransform
                && rectTransform.localScale.x == 0f
                && rectTransform.localScale.y == 0f)
            {
                rectTransform.localScale = new Vector3(1f, 1f, 1f);
            }
        }

        if (cam == null)
        {
            cam = Camera.main;
        }
    }

    private void Start()
    {
        if (cam == null)
        {
            cam = GetActiveCamera();
        }

        RefreshGridBoundsFromMasterGrid();
        if (gameMaster != null && gameMaster.choicePanel != null && cam != null)
        {
            menuWidth = gameMaster.choicePanel.GetComponent<RectTransform>().rect.width * cam.orthographicSize * 2 / Screen.height;
        }
    }

    public void RefreshGridBoundsFromMasterGrid()
    {
        gridMin = new Vector2(-1, -1);
        if (gameMaster == null)
        {
            return;
        }

        int gridWidth = gameMaster.gridX;
        int gridHeight = gameMaster.gridY;
        if (gridWidth <= 0 && gameMaster.masterGrid != null)
        {
            gridWidth = gameMaster.masterGrid.gridX;
            gridHeight = gameMaster.masterGrid.gridY;
        }

        if (gridWidth > 0 && gridHeight > 0)
        {
            gridMax = new Vector2(gridWidth + 1, gridHeight + 1);
        }
    }

    private Camera GetActiveCamera()
    {
        if (cam != null)
        {
            return cam;
        }

        if (camTransform != null)
        {
            cam = camTransform.GetComponent<Camera>();
        }

        if (cam == null)
        {
            cam = Camera.main;
        }

        return cam;
    }

    private Transform GetCameraTransform()
    {
        if (camTransform != null)
        {
            return camTransform;
        }

        Camera activeCamera = GetActiveCamera();
        return activeCamera != null ? activeCamera.transform : transform;
    }

    public bool IsDragging() => isDragging;

    void Update()
    {
        if (gameMaster != null && gameMaster.sequenceManager != null && gameMaster.sequenceManager.SuppressNonDialogueGameplayInput())
        {
            return;
        }

        if((GameMaster.CPU_isOn && GameMaster.CPU_PlayersList[GameMaster.playerTurn] && !GameMaster.isGameComplete))
        {
            return; // Do not allow camera movement during CPU turns unless game is over.
        }
        Vector2 inputPosition;
        bool isPressing = false;
        bool isPressed = false;
        bool isReleased = false;
        

        // Handle both mouse and touch input
        if (Touchscreen.current != null && Touchscreen.current.primaryTouch.press.isPressed)// && !wasTouchingLastFrame)
        {
            inputPosition = Touchscreen.current.primaryTouch.position.ReadValue();
            isPressing = true;
            isPressed = Touchscreen.current.primaryTouch.press.wasPressedThisFrame;
            //isReleased = Touchscreen.current.primaryTouch.press.wasReleasedThisFrame;
            wasTouchingLastFrame = true;
            //Debug.Log($"touchscreen touched!");
        }else if (wasTouchingLastFrame)
        {
            inputPosition = Touchscreen.current.primaryTouch.position.ReadValue();
            isReleased = true;
            //Debug.Log($"touchscreen touched! Was it released this frame? {isReleased}");
            wasTouchingLastFrame = false;
        }
        else if (Mouse.current != null)
        {
            inputPosition = Mouse.current.position.ReadValue();
            isPressing = Mouse.current.leftButton.isPressed;
            isPressed = Mouse.current.leftButton.wasPressedThisFrame;
            isReleased = Mouse.current.leftButton.wasReleasedThisFrame;
        }
        else
        {
            return;
        }

        // Detect UI elements properly on mobile
        if (isPressed)
        {
            if (EventSystem.current.IsPointerOverGameObject() || IsPointerOverUI(inputPosition))
            {
                isMouseDownOnClickableObject = true;
                //Debug.Log("clickable element clicked!");
                return;
            }

            isMouseDownOnClickableObject = IsPointerOverClickableObject(inputPosition) && isDragging;
            dragOrigin = inputPosition;
            isDragging = false;
            isSnappingBack = false;
        }

        if (isPressing)
        {
            if (isMouseDownOnClickableObject) return;

            if (!isDragging && Vector3.Distance(dragOrigin, inputPosition) > dragThreshold)
            {
                isDragging = true;
            }

            if (isDragging)
            {
                Camera activeCamera = GetActiveCamera();
                Vector3 direction = activeCamera.ScreenToWorldPoint(dragOrigin) - activeCamera.ScreenToWorldPoint(inputPosition);
                direction.z = 0;
                GetCameraTransform().position += direction;
                dragOrigin = inputPosition;
                ApplyCameraBounds();
            }
        }

        if (isReleased)
        {
            //Debug.Log($"mouse released!, dragging = {isDragging}, isMouseDown? {isMouseDownOnClickableObject}");
            if (!isDragging && !isMouseDownOnClickableObject)
            {
                ClickableObject clickableObject = GetClickableObjectUnderPointer(inputPosition);
                if (clickableObject != null)
                {
                    HandleObjectClick(clickableObject);
                }
                else if (gameMaster != null && gameMaster.sequenceManager != null)
                {
                    gameMaster.sequenceManager.NotifyWrongGameplayWorldClick();
                }
            }

            isDragging = false;
            isMouseDownOnClickableObject = false;
            StartSnapBack();
        }

        if (isSnappingBack)
        {
            Transform cameraTransform = GetCameraTransform();
            cameraTransform.position = Vector3.Lerp(cameraTransform.position, snapBackTarget, snapBackSpeed * Time.deltaTime);
            if (Vector3.Distance(cameraTransform.position, snapBackTarget) < 0.01f)
            {
                cameraTransform.position = snapBackTarget;
                isSnappingBack = false;
            }
        }
    }

    public void SetPosition(Vector2 targetPos, float duration = 0.3f)
    {
        StopActiveMove();
        ClearFollowTarget();
        isSnappingBack = false;
        activeMoveCoroutine = StartCoroutine(SmoothMoveToRoutine(targetPos, duration));
    }

    public IEnumerator MoveToAndWait(Vector2 targetPos, float duration = 0.3f)
    {
        StopActiveMove();
        ClearFollowTarget();
        isSnappingBack = false;
        yield return SmoothMoveTo(targetPos, duration);
    }

    private void StopActiveMove()
    {
        if (activeMoveCoroutine != null)
        {
            StopCoroutine(activeMoveCoroutine);
            activeMoveCoroutine = null;
        }
    }

    private IEnumerator SmoothMoveToRoutine(Vector2 targetPos, float duration)
    {
        yield return SmoothMoveTo(targetPos, duration);
        activeMoveCoroutine = null;
    }

    /*    private IEnumerator SmoothMoveTo(Vector2 targetPos, float duration)
        {
            Vector3 startPos = cam.transform.position;
            Vector3 endPos = new Vector3(targetPos.x, targetPos.y, startPos.z);
            float elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.SmoothStep(0f, 1f, elapsed / duration);
                cam.transform.position = Vector3.Lerp(startPos, endPos, t);
                yield return null;
            }

            cam.transform.position = endPos;
        }*/

    private IEnumerator SmoothMoveTo(Vector2 targetPos, float duration)
    {
        Transform cameraTransform = GetCameraTransform();
        Vector3 startPos = cameraTransform.position;
        Vector3 endPos = new Vector3(targetPos.x, targetPos.y, startPos.z);
        float elapsed = 0f;
        float moveDuration = Mathf.Max(duration, 0.01f);

        while (elapsed < moveDuration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / moveDuration;
            float curvedT = 0.5f * (1 - Mathf.Cos(t * Mathf.PI));
            cameraTransform.position = Vector3.Lerp(startPos, endPos, curvedT);
            yield return null;
        }

        cameraTransform.position = endPos;
        snapBackTarget = endPos;
        isSnappingBack = false;
    }



    private void ApplyCameraBounds()
    {
        Camera activeCamera = GetActiveCamera();
        if (activeCamera == null)
        {
            return;
        }

        Transform cameraTransform = GetCameraTransform();
        Vector3 clampedPosition = cameraTransform.position;
        float camHeight = activeCamera.orthographicSize;
        float camWidth = camHeight * activeCamera.aspect;
        isMenuDisplayed = gameMaster.choicePanel.gameObject.activeSelf;
        float rightBoundaryOffset = isMenuDisplayed ? boundaryOffset + menuWidth : boundaryOffset;

        clampedPosition.x = Mathf.Clamp(
            clampedPosition.x,
            gridMin.x + camWidth - boundaryOffset - softBoundaryPadding,
            gridMax.x - camWidth + rightBoundaryOffset + softBoundaryPadding
        );

        clampedPosition.y = Mathf.Clamp(
            clampedPosition.y,
            gridMin.y + camHeight - boundaryOffset - softBoundaryPadding,
            gridMax.y - camHeight + boundaryOffset + softBoundaryPadding
        );

        cameraTransform.position = clampedPosition;
    }

    /*[SerializeField] public float minVisiblePadding = 2f; // how much of the grid must always remain visible

    private void ApplyCameraBounds()
    {
        Vector3 clampedPosition = cam.transform.position;
        float camHeight = cam.orthographicSize;
        float camWidth = camHeight * cam.aspect;

        isMenuDisplayed = gameMaster.choicePanel.gameObject.activeSelf;
        float rightBoundaryOffset = isMenuDisplayed ? boundaryOffset + menuWidth : boundaryOffset;

        // Center of the grid
        float centerX = (gridMin.x + gridMax.x) / 2f;
        float centerY = (gridMin.y + gridMax.y) / 2f;

        // Half-size of the grid
        float halfGridWidth = (gridMax.x - gridMin.x) / 2f;
        float halfGridHeight = (gridMax.y - gridMin.y) / 2f;

        // How far the camera can move away from the center
        float maxXOffset = Mathf.Max(0, halfGridWidth - camWidth + minVisiblePadding);
        float maxYOffset = Mathf.Max(0, halfGridHeight - camHeight + minVisiblePadding);

        // Clamp camera within those bounds
        clampedPosition.x = Mathf.Clamp(clampedPosition.x, centerX - maxXOffset, centerX + maxXOffset);
        clampedPosition.y = Mathf.Clamp(clampedPosition.y, centerY - maxYOffset, centerY + maxYOffset);

        cam.transform.position = clampedPosition;
    }*/

    /*private void StartSnapBack()
    {
        snapBackTarget = cam.transform.position;
        float camHeight = cam.orthographicSize;
        float camWidth = camHeight * cam.aspect;
        isMenuDisplayed = gameMaster.choicePanel.gameObject.activeSelf;
        float rightBoundaryOffset = isMenuDisplayed ? menuWidth : 0f;


        snapBackTarget.x = Mathf.Clamp(
            snapBackTarget.x,
            gridMin.x + camWidth - snapBackRelaxFactor,
            gridMax.x - camWidth + rightBoundaryOffset + snapBackRelaxFactor);

        snapBackTarget.y = Mathf.Clamp(
            snapBackTarget.y,
            gridMin.y + camHeight - snapBackRelaxFactor,
            gridMax.y - camHeight + snapBackRelaxFactor);

        isSnappingBack = true;
    }*/

    private void StartSnapBack()
    {
        Camera activeCamera = GetActiveCamera();
        if (activeCamera == null)
        {
            return;
        }

        Transform cameraTransform = GetCameraTransform();
        float camHeight = activeCamera.orthographicSize;
        float camWidth = camHeight * activeCamera.aspect;

        isMenuDisplayed = gameMaster.choicePanel.gameObject.activeSelf;
        float rawMenuWidth = gameMaster.choicePanel.GetComponent<RectTransform>().rect.width;
        float screenUnitsPerPixel = activeCamera.orthographicSize * 2 / Screen.height;
        float menuWidthWorldUnits = rawMenuWidth * screenUnitsPerPixel;

        float maxRightOffset = camWidth;
        float rightBoundaryOffset = isMenuDisplayed
            ? Mathf.Min(menuWidthWorldUnits, maxRightOffset)
            : 0f;

        float gridWidth = gridMax.x - gridMin.x;
        float gridHeight = gridMax.y - gridMin.y;

        float minVisibleY = 1f;

        float xRelax = Mathf.Clamp(snapBackRelaxFactor, 0f, gridWidth / 2f);
        float yRelax = Mathf.Clamp(snapBackRelaxFactor, 0f, gridHeight / 2f);

        float minX = gridMin.x + camWidth - xRelax;
        float maxX = gridMax.x - camWidth + rightBoundaryOffset + xRelax;

        float minY = gridMin.y + minVisibleY;
        float maxY = gridMax.y - minVisibleY;

        float centerY = Mathf.Clamp(cameraTransform.position.y, minY, maxY);

        if (gridHeight <= 2 * camHeight)
        {
            float buffer = Mathf.Clamp(yRelax, 0, camHeight - minVisibleY);
            minY = gridMin.y - buffer;
            maxY = gridMax.y + buffer;
            centerY = Mathf.Clamp(cameraTransform.position.y, minY, maxY);
        }

        snapBackTarget = new Vector3(
            Mathf.Clamp(cameraTransform.position.x, minX, maxX),
            centerY,
            cameraTransform.position.z
        );

        isSnappingBack = true;
    }









    private bool IsPointerOverClickableObject(Vector2 position)
    {
       
        RaycastHit2D hit = Physics2D.Raycast(GetActiveCamera().ScreenToWorldPoint(position), Vector2.zero);
/*        if (hit.collider == null)
            Debug.LogWarning("hit collider is null");*/
        return hit.collider != null && hit.collider.GetComponent<ClickableObject>() != null;
    }

    private ClickableObject GetClickableObjectUnderPointer(Vector2 position)
    {
        RaycastHit2D hit = Physics2D.Raycast(GetActiveCamera().ScreenToWorldPoint(position), Vector2.zero);
        return hit.collider != null ? hit.collider.GetComponent<ClickableObject>() : null;
    }

    private void HandleObjectClick(ClickableObject clickableObject)
    {
        clickableObject.HandleClick();
        Camera activeCamera = GetActiveCamera();
        Transform cameraTransform = GetCameraTransform();
        Vector3 objectPosition = clickableObject.transform.position;
        float menuWidthInWorldUnits = gameMaster.choicePanel.GetComponent<RectTransform>().rect.width * activeCamera.orthographicSize * 2 / Screen.height;
        float camHeight = activeCamera.orthographicSize;
        float camWidth = camHeight * activeCamera.aspect;
        float rightEdgeOfCamera = cameraTransform.position.x + camWidth;
        isMenuDisplayed = gameMaster.choicePanel.gameObject.activeSelf;

        if (objectPosition.x > rightEdgeOfCamera - menuWidthInWorldUnits && isMenuDisplayed)
        {
            float targetX = objectPosition.x + menuWidthInWorldUnits - camWidth;
            cameraTransform.position = new Vector3(targetX, cameraTransform.position.y, cameraTransform.position.z);
        }
    }

    private bool IsPointerOverUI(Vector2 position)
    {
        PointerEventData eventData = new PointerEventData(EventSystem.current) { position = position };
        var results = new System.Collections.Generic.List<RaycastResult>();
        EventSystem.current.RaycastAll(eventData, results);
        return results.Count > 0;
    }

    public void SnapCameraToUnitCluster(int playerTurn)
    {
        List<BaseUnit> units = MasterGrid.playerUnits[playerTurn];
        if (units == null || units.Count == 0) return;

        const float clusterRadius = 5f; // How far to search for nearby units
        Vector2 bestCenter = Vector2.zero;
        int maxCount = 0;

        foreach (BaseUnit unit in units)
        {
            if (unit == null) continue;

            Vector2 center = unit.transform.position;
            int count = 0;

            foreach (BaseUnit other in units)
            {
                if (other == null) continue;
                if (Vector2.Distance(center, other.transform.position) <= clusterRadius)
                    count++;
            }

            if (count > maxCount)
            {
                maxCount = count;
                bestCenter = center;
            }
        }

        SetPosition(bestCenter);
    }




    public void SetFollowTarget(Transform target)
    {
        followTarget = target;
    }

    public void ClearFollowTarget()
    {
        followTarget = null;
    }

    private void LateUpdate()
    {
        if (followTarget != null)
        {
            Vector3 targetPos = new Vector3(followTarget.position.x, followTarget.position.y, camTransform.position.z);
            camTransform.position = Vector3.Lerp(camTransform.position, targetPos, followLerpSpeed * Time.deltaTime);
        }
    }
}