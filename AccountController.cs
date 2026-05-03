using ConnectApp.Data;
using ConnectApp.Models;
using ConnectApp.Models.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ConnectApp.Controllers
{
    public class AccountController : Controller
    {
        // ── Session Keys ────────────────────────────────────────────────
        private const string SessionUserId = "UserId";
        private const string SessionUserName = "UserFullName";
        private const string SessionUserPic = "UserProfilePic";

        // ── Image Upload Settings ────────────────────────────────────────
        private const string ProfileUploadsFolder = "uploads/profiles";
        private readonly string[] _allowedExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
        private const long MaxFileSizeBytes = 5 * 1024 * 1024; // 5 MB

        private readonly ApplicationDbContext _db;
        private readonly IWebHostEnvironment _env;

        public AccountController(ApplicationDbContext db, IWebHostEnvironment env)
        {
            _db = db;
            _env = env;
        }

        // ====================================================================
        // Register — GET
        // ====================================================================
        [HttpGet]
        public IActionResult Register()
        {
            // تم التعديل: إذا كان مسجل دخول نرسله لصفحة الأصدقاء
            if (IsAuthenticated())
                return RedirectToAction("Chats", "Friends");

            return View();
        }

        // ====================================================================
        // Register — POST
        // ====================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(RegisterVM model)
        {
            if (!ModelState.IsValid) return View(model);

            bool emailTaken = await _db.Users
                .AnyAsync(u => u.Email == model.Email.Trim().ToLower());

            if (emailTaken)
            {
                ViewData["ErrorMessage"] = "هذا البريد الإلكتروني مسجّل بالفعل.";
                return View(model);
            }

            string? picPath = null;
            if (model.ProfilePicture is { Length: > 0 })
            {
                string? uploadError = ValidateImage(model.ProfilePicture);
                if (uploadError is not null)
                {
                    ViewData["ErrorMessage"] = uploadError;
                    return View(model);
                }
                picPath = await SaveProfilePictureAsync(model.ProfilePicture);
            }

            string hashedPassword = BCrypt.Net.BCrypt.HashPassword(model.Password, workFactor: 12);

            var newUser = new User
            {
                FullName = model.FullName.Trim(),
                Email = model.Email.Trim().ToLower(),
                Password = hashedPassword,
                ProfilePic = picPath,
                IsOnline = false // يبقى غير متصل حتى يسجل دخوله يدوياً
            };

            try
            {
                _db.Users.Add(newUser);
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                ViewData["ErrorMessage"] = "حدث خطأ أثناء إنشاء الحساب.";
                return View(model);
            }

            // تم التعديل: نستخدم TempData لإظهار رسالة نجاح في صفحة الـ Login
            TempData["SuccessMessage"] = "تم إنشاء الحساب بنجاح! يمكنك الآن تسجيل الدخول.";
            return RedirectToAction("Login");
        }

        // ====================================================================
        // Login — GET
        // ====================================================================
        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            // تم التعديل: إذا كان مسجل دخول نرسله لصفحة الأصدقاء
            if (IsAuthenticated())
                return RedirectToLocal(returnUrl);

            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        // ====================================================================
        // Login — POST
        // ====================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginVM model, string? returnUrl = null)
        {
            ViewData["ReturnUrl"] = returnUrl;

            if (!ModelState.IsValid) return View(model);

            var user = await _db.Users
                .FirstOrDefaultAsync(u => u.Email == model.Email.Trim().ToLower());

            if (user is null || !BCrypt.Net.BCrypt.Verify(model.Password, user.Password))
            {
                ViewData["ErrorMessage"] = "البريد الإلكتروني أو كلمة المرور غير صحيحة.";
                return View(model);
            }

            user.IsOnline = true;
            await _db.SaveChangesAsync();

            SetSession(user);

            // تم التعديل: التوجيه لصفحة الأصدقاء
            return RedirectToLocal(returnUrl);
        }

        // ====================================================================
        // Logout — POST
        // ====================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            var userId = HttpContext.Session.GetInt32(SessionUserId);

            if (userId.HasValue)
            {
                var user = await _db.Users.FindAsync(userId.Value);
                if (user is not null)
                {
                    user.IsOnline = false;
                    await _db.SaveChangesAsync();
                }
            }

            HttpContext.Session.Clear();
            return RedirectToAction("Login");
        }

        // ── Private Helper Methods ──────────────────────────────────────────

        private bool IsAuthenticated()
            => HttpContext.Session.GetInt32(SessionUserId).HasValue;

        private void SetSession(User user)
        {
            HttpContext.Session.SetInt32(SessionUserId, user.UserId);
            HttpContext.Session.SetString(SessionUserName, user.FullName);
            HttpContext.Session.SetString(SessionUserPic, user.ProfilePic ?? "/images/default-avatar.png");
        }

        private IActionResult RedirectToLocal(string? returnUrl)
        {
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);

            // تم التعديل: الوجهة الافتراضية الآن هي Chats في FriendsController
            return RedirectToAction("Chats", "Friends");
        }

        private string? ValidateImage(IFormFile file)
        {
            if (file.Length > MaxFileSizeBytes)
                return "حجم الصورة يجب ألا يتجاوز 5 ميغابايت.";

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!_allowedExtensions.Contains(ext))
                return "صيغة الصورة غير مدعومة.";

            return null;
        }

        private async Task<string> SaveProfilePictureAsync(IFormFile file)
        {
            string uploadDir = Path.Combine(_env.WebRootPath, ProfileUploadsFolder);
            Directory.CreateDirectory(uploadDir);

            string ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            string uniqueName = $"{Guid.NewGuid():N}{ext}";
            string fullPath = Path.Combine(uploadDir, uniqueName);

            await using var stream = new FileStream(fullPath, FileMode.Create);
            await file.CopyToAsync(stream);

            return $"/{ProfileUploadsFolder}/{uniqueName}";
        }
    }
}
